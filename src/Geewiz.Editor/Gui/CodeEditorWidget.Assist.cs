using System.Numerics;
using Geewiz.Editor.Text;
using ImGuiNET;

namespace Geewiz.Editor.Host;

// The suggestion list, signature help and hover tip, drawn over everything else (they can stick out of the editor's window).
sealed partial class CodeEditorWidget
{
    static readonly Vector4 PopupBackground = Rgb(0x252526);
    static readonly Vector4 PopupBorder = Rgb(0x454545);
    static readonly Vector4 PopupText = Rgb(0xCCCCCC);
    static readonly Vector4 PopupDim = Rgb(0x9D9D9D);
    static readonly Vector4 PopupSelected = Rgb(0x04395E);
    static readonly Vector4 PopupMatch = Rgb(0x18A3FF);
    static readonly Vector4 ActiveParameter = Rgb(0x4FC1FF);

    const int VisibleRows = 9;
    const float DocWidth = 360f;

    // Where the list was drawn last frame, so a click can pick a row.
    bool _listShown;
    Vector2 _listMin, _listMax;
    float _rowHeight;
    int _listFirst;

    /// <summary>Dev hook (--exec mouse:x:y): hovering acts as if the pointer were here, since a script can't move the real one.</summary>
    internal static Vector2? DevPointer { get; set; }

    // The mouse resting on a word asks for a tip once it has stayed put for a moment.
    TextPosition? _hoverTarget;
    double _hoverSince;

    static (string Letter, Vector4 Color) Badge(CompletionKind kind) => kind switch
    {
        CompletionKind.Method => ("m", Rgb(0xB180D7)),
        CompletionKind.Property => ("p", Rgb(0x75BEFF)),
        CompletionKind.Field => ("f", Rgb(0x75BEFF)),
        CompletionKind.Variable => ("x", Rgb(0x75BEFF)),
        CompletionKind.Constant => ("c", Rgb(0x4FC1FF)),
        CompletionKind.EnumMember => ("e", Rgb(0x4FC1FF)),
        CompletionKind.Event => ("v", Rgb(0xEE9D28)),
        CompletionKind.Class => ("C", Rgb(0xEE9D28)),
        CompletionKind.Struct => ("S", Rgb(0xEE9D28)),
        CompletionKind.Interface => ("I", Rgb(0x75BEFF)),
        CompletionKind.Enum => ("E", Rgb(0xEE9D28)),
        CompletionKind.Delegate => ("D", Rgb(0xEE9D28)),
        CompletionKind.TypeParameter => ("T", Rgb(0xEE9D28)),
        CompletionKind.Namespace => ("N", Rgb(0xCCCCCC)),
        _ => ("k", Rgb(0xCCCCCC)),
    };

    bool OverList(Vector2 point) => _listShown && point.X >= _listMin.X && point.X < _listMax.X && point.Y >= _listMin.Y && point.Y < _listMax.Y;

    /// <summary>A click on a suggestion picks it. True when the click was used.</summary>
    bool ClickList(CodeDocument document, Vector2 mouse)
    {
        if (!OverList(mouse)) return false;
        _assist.Accept(document, _listFirst + (int)((mouse.Y - _listMin.Y - 2) / _rowHeight));
        return true;
    }

    /// <summary>Asks for a tip when the mouse rests on a word; hides it when the mouse leaves that word.</summary>
    void TrackHover(CodeDocument document, Vector2 mouse, bool over, Vector2 origin, Vector2 scroll, float gutterWidth, float charWidth, float lineHeight)
    {
        TextPosition? target = null;
        if (DevPointer is { } fake) { mouse = fake; over = true; }
        if (over && _assist.Completion is null && !OverList(mouse) && !_dragging)
        {
            var line = Math.Clamp((int)((mouse.Y - origin.Y + scroll.Y) / lineHeight), 0, document.LineCount - 1);
            var visual = (mouse.X - origin.X - gutterWidth + scroll.X) / charWidth;
            var text = document.Lines[line];
            if (visual >= 0 && visual < VisualColumn(text, text.Length)) target = new TextPosition(line, ColumnFromVisual(text, visual - 0.5f));
        }

        if (target is null)
        {
            _hoverTarget = null;
            _assist.ClearHover();
            return;
        }
        if (target != _hoverTarget)
        {
            _hoverTarget = target;
            _hoverSince = ImGui.GetTime();
            if (!_assist.OverTip(target.Value)) _assist.ClearHover();
        }
        else if (ImGui.GetTime() - _hoverSince >= 0.4 && _assist.Tip is null)
        {
            _assist.Hover(document, target);
        }
    }

    void DrawAssist(CodeDocument document, Vector2 origin, Vector2 scroll, Vector2 viewSize, float textLeft, float charWidth, float lineHeight)
    {
        _listShown = false;
        if (_assist.Completion is null && _assist.Signature is null && _assist.Tip is null) return;

        var cursor = document.Cursor;
        var caretY = origin.Y + cursor.Line * lineHeight - scroll.Y;
        var visible = caretY >= origin.Y - 1 && caretY + lineHeight <= origin.Y + viewSize.Y + 1;
        var draw = ImGui.GetForegroundDrawList();
        var display = ImGui.GetIO().DisplaySize;

        float XOf(int line, int column) => textLeft + VisualColumn(document.Lines[Math.Clamp(line, 0, document.LineCount - 1)], column) * charWidth;

        if (visible && _assist.Completion is { } list)
            DrawList(draw, list, new Vector2(XOf(list.Start.Line, list.Start.Column), caretY), charWidth, lineHeight, display);
        if (visible && _assist.Signature is { } signature)
            DrawSignature(draw, signature, new Vector2(XOf(cursor.Line, cursor.Column), caretY), lineHeight, display, aboveOnly: _assist.Completion is not null);
        if (_assist.Tip is { } tip && _assist.Completion is null)
        {
            var y = origin.Y + tip.Start.Line * lineHeight - scroll.Y;
            if (y >= origin.Y - 1 && y + lineHeight <= origin.Y + viewSize.Y + 1)
                DrawTip(draw, tip, new Vector2(XOf(tip.Start.Line, tip.Start.Column), y), lineHeight, display);
        }
    }

    void DrawList(ImDrawListPtr draw, CompletionSession session, Vector2 word, float charWidth, float lineHeight, Vector2 display)
    {
        var matches = session.Matches;
        var rows = Math.Min(VisibleRows, matches.Count);
        if (session.Selected < _listFirst) _listFirst = session.Selected;
        if (session.Selected >= _listFirst + rows) _listFirst = session.Selected - rows + 1;
        _listFirst = Math.Clamp(_listFirst, 0, Math.Max(0, matches.Count - rows));

        string DetailOf(CompletionItem item) => (item.Detail ?? "") + (item.Overloads > 1 ? $" (+{item.Overloads - 1})" : "");
        var labelChars = 0;
        var detailChars = 0;
        for (var i = _listFirst; i < _listFirst + rows; i++)
        {
            labelChars = Math.Max(labelChars, matches[i].Label.Length);
            detailChars = Math.Max(detailChars, Math.Min(36, DetailOf(matches[i]).Length));
        }
        var width = MathF.Max(240f, 30f + labelChars * charWidth + (detailChars > 0 ? 24f + detailChars * charWidth : 0f) + 8f);
        var rowHeight = MathF.Round(lineHeight * 0.95f);
        var height = rows * rowHeight + 4f;

        var x = MathF.Max(4f, MathF.Min(word.X - 24f, display.X - width - 4f));
        var top = word.Y + lineHeight + 2f;
        if (top + height > display.Y - 4f) top = word.Y - height - 2f; // no room below: above the line
        _listShown = true;
        _listMin = new Vector2(x, top);
        _listMax = new Vector2(x + width, top + height);
        _rowHeight = rowHeight;

        draw.AddRectFilled(_listMin, _listMax, ImGui.GetColorU32(PopupBackground), 3f);
        draw.AddRect(_listMin, _listMax, ImGui.GetColorU32(PopupBorder), 3f);

        var textTop = (rowHeight - ImGui.GetTextLineHeight()) / 2f;
        for (var row = 0; row < rows; row++)
        {
            var index = _listFirst + row;
            var item = matches[index];
            var y = top + 2f + row * rowHeight;
            if (index == session.Selected)
                draw.AddRectFilled(new Vector2(x + 1, y), new Vector2(x + width - 1, y + rowHeight), ImGui.GetColorU32(PopupSelected));

            var (letter, color) = Badge(item.Kind);
            draw.AddText(new Vector2(x + 9f, y + textTop), ImGui.GetColorU32(color), letter);

            var labelX = x + 26f;
            var matched = item.Label.StartsWith(session.Prefix, StringComparison.OrdinalIgnoreCase) ? session.Prefix.Length : 0;
            if (matched > 0)
            {
                draw.AddText(new Vector2(labelX, y + textTop), ImGui.GetColorU32(PopupMatch), item.Label[..matched]);
                draw.AddText(new Vector2(labelX + matched * charWidth, y + textTop), ImGui.GetColorU32(PopupText), item.Label[matched..]);
            }
            else draw.AddText(new Vector2(labelX, y + textTop), ImGui.GetColorU32(PopupText), item.Label);

            var detail = DetailOf(item);
            if (detail.Length > 36) detail = detail[..35] + "…";
            if (detail.Length > 0)
                draw.AddText(new Vector2(x + width - 8f - detail.Length * charWidth, y + textTop), ImGui.GetColorU32(PopupDim), detail);
        }

        // A thin marker shows there's more above or below.
        if (matches.Count > rows)
        {
            var track = height - 4f;
            var barHeight = MathF.Max(12f, track * rows / matches.Count);
            var barTop = top + 2f + (track - barHeight) * _listFirst / (matches.Count - rows);
            draw.AddRectFilled(new Vector2(x + width - 4f, barTop), new Vector2(x + width - 2f, barTop + barHeight), ImGui.GetColorU32(PopupBorder));
        }

        // What the highlighted item is, beside the list.
        if (session.Current is { } current && (current.Detail is { Length: > 0 } || current.Documentation is { Length: > 0 }))
        {
            var docs = current.Documentation;
            var head = (current.Detail ?? current.Label) + (current.Overloads > 1 ? $"   (+{current.Overloads - 1} overload{(current.Overloads > 2 ? "s" : "")})" : "");
            DrawNote(draw, head, docs, new Vector2(x + width + 4f, top), new Vector2(x - DocWidth - 4f, top), display, DocWidth);
        }
    }

    /// <summary>A box with a bold-ish signature line and wrapped text under it; goes to the right of the list, or the left when there's no room.</summary>
    static void DrawNote(ImDrawListPtr draw, string head, string? body, Vector2 right, Vector2 left, Vector2 display, float width)
    {
        var font = ImGui.GetFont();
        var size = ImGui.GetFontSize();
        const float pad = 8f;
        var headSize = ImGui.CalcTextSize(head, false, width - pad * 2);
        var bodySize = string.IsNullOrWhiteSpace(body) ? Vector2.Zero : ImGui.CalcTextSize(body, false, width - pad * 2);
        var height = pad * 2 + headSize.Y + (bodySize.Y > 0 ? bodySize.Y + 6f : 0f);
        var at = right.X + width > display.X - 4f ? left : right;
        at = new Vector2(MathF.Max(4f, at.X), MathF.Min(at.Y, display.Y - height - 4f));

        draw.AddRectFilled(at, at + new Vector2(width, height), ImGui.GetColorU32(PopupBackground), 3f);
        draw.AddRect(at, at + new Vector2(width, height), ImGui.GetColorU32(PopupBorder), 3f);
        draw.AddText(font, size, at + new Vector2(pad, pad), ImGui.GetColorU32(PopupText), head, width - pad * 2);
        if (bodySize.Y > 0)
            draw.AddText(font, size, at + new Vector2(pad, pad + headSize.Y + 6f), ImGui.GetColorU32(PopupDim), body!, width - pad * 2);
    }

    void DrawSignature(ImDrawListPtr draw, SignatureHelp help, Vector2 caret, float lineHeight, Vector2 display, bool aboveOnly)
    {
        var signature = help.Signatures[Math.Clamp(help.Selected, 0, help.Signatures.Count - 1)];
        const float pad = 8f;

        // Pieces in order, so the active parameter can stand out.
        var pieces = new List<(string Text, Vector4 Color)> { (signature.Prefix, PopupText) };
        for (var i = 0; i < signature.Parameters.Count; i++)
        {
            if (i > 0) pieces.Add((", ", PopupText));
            pieces.Add((signature.Parameters[i].Label, i == help.ActiveParameter ? ActiveParameter : PopupDim));
        }
        pieces.Add((signature.Suffix, PopupText));
        if (help.Signatures.Count > 1) pieces.Add(($"  (+{help.Signatures.Count - 1})", PopupDim));

        var headWidth = pieces.Sum(p => ImGui.CalcTextSize(p.Text).X);
        var note = help.ActiveParameter >= 0 && help.ActiveParameter < signature.Parameters.Count && signature.Parameters[help.ActiveParameter] is { Documentation: { Length: > 0 } paramDoc } active
            ? $"{active.Name}: {paramDoc}" : null;
        var width = MathF.Min(display.X - 16f, MathF.Max(headWidth, 260f) + pad * 2);
        var docWidth = width - pad * 2;
        var docs = signature.Documentation;
        var docHeight = string.IsNullOrWhiteSpace(docs) ? 0f : ImGui.CalcTextSize(docs, false, docWidth).Y + 4f;
        var noteHeight = note is null ? 0f : ImGui.CalcTextSize(note, false, docWidth).Y + 4f;
        var height = pad * 2 + ImGui.GetTextLineHeight() + docHeight + noteHeight;

        var x = MathF.Max(4f, MathF.Min(caret.X, display.X - width - 4f));
        var y = caret.Y - height - 3f;
        if (y < 4f && !aboveOnly) y = caret.Y + lineHeight + 3f; // no room above: below the line
        draw.AddRectFilled(new Vector2(x, y), new Vector2(x + width, y + height), ImGui.GetColorU32(PopupBackground), 3f);
        draw.AddRect(new Vector2(x, y), new Vector2(x + width, y + height), ImGui.GetColorU32(PopupBorder), 3f);

        var cursorX = x + pad;
        foreach (var (text, color) in pieces)
        {
            draw.AddText(new Vector2(cursorX, y + pad), ImGui.GetColorU32(color), text);
            cursorX += ImGui.CalcTextSize(text).X;
        }
        var next = y + pad + ImGui.GetTextLineHeight() + 4f;
        var font = ImGui.GetFont();
        var size = ImGui.GetFontSize();
        if (docHeight > 0)
        {
            draw.AddText(font, size, new Vector2(x + pad, next), ImGui.GetColorU32(PopupDim), docs!, docWidth);
            next += docHeight;
        }
        if (note is not null) draw.AddText(font, size, new Vector2(x + pad, next), ImGui.GetColorU32(ActiveParameter), note, docWidth);
    }

    void DrawTip(ImDrawListPtr draw, QuickInfo tip, Vector2 token, float lineHeight, Vector2 display)
    {
        var width = 420f;
        var font = ImGui.GetFont();
        var size = ImGui.GetFontSize();
        const float pad = 8f;
        var head = tip.Signature;
        var headSize = ImGui.CalcTextSize(head, false, width - pad * 2);
        var body = tip.Documentation;
        var bodySize = string.IsNullOrWhiteSpace(body) ? Vector2.Zero : ImGui.CalcTextSize(body, false, width - pad * 2);
        var height = pad * 2 + headSize.Y + (bodySize.Y > 0 ? bodySize.Y + 6f : 0f);

        var x = MathF.Max(4f, MathF.Min(token.X, display.X - width - 4f));
        var y = token.Y + lineHeight + 2f;
        if (y + height > display.Y - 4f) y = token.Y - height - 2f;
        draw.AddRectFilled(new Vector2(x, y), new Vector2(x + width, y + height), ImGui.GetColorU32(PopupBackground), 3f);
        draw.AddRect(new Vector2(x, y), new Vector2(x + width, y + height), ImGui.GetColorU32(PopupBorder), 3f);
        draw.AddText(font, size, new Vector2(x + pad, y + pad), ImGui.GetColorU32(PopupText), head, width - pad * 2);
        if (bodySize.Y > 0)
            draw.AddText(font, size, new Vector2(x + pad, y + pad + headSize.Y + 6f), ImGui.GetColorU32(PopupDim), body!, width - pad * 2);
    }
}
