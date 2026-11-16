using Geewiz.Core;

namespace Geewiz.Editor.Text;

/// <summary>
/// An open completion list being narrowed as the user types. Pure logic (no drawing): the editor shows
/// <see cref="Matches"/> with <see cref="Selected"/> highlighted.
/// </summary>
public sealed class CompletionSession
{
    readonly CompletionList _list;
    List<CompletionItem> _matches = [];
    bool _chosen;

    public CompletionSession(CompletionList list, bool keepWhenEmpty = false)
    {
        _list = list;
        KeepWhenEmpty = keepWhenEmpty;
        Filter("");
    }

    /// <summary>Asked for with the shortcut: stays open with nothing typed (otherwise emptying the word, other than after a dot, closes it).</summary>
    public bool KeepWhenEmpty { get; }

    /// <summary>Where the word being completed starts.</summary>
    public TextPosition Start => _list.Start;

    /// <summary>What's been typed of it.</summary>
    public string Prefix { get; private set; } = "";

    /// <summary>The items that fit <see cref="Prefix"/>, best first.</summary>
    public IReadOnlyList<CompletionItem> Matches => _matches;

    public int Selected { get; private set; }
    public CompletionItem? Current => Selected >= 0 && Selected < _matches.Count ? _matches[Selected] : null;

    /// <summary>Narrows the list to what fits <paramref name="prefix"/>. Keeps the item the user moved to, if it still fits.</summary>
    public void Filter(string prefix)
    {
        var keep = _chosen ? Current : null;
        Prefix = prefix;
        _matches = _list.Items
            .Select(item => (Item: item, Score: Score(item.Label, prefix)))
            .Where(m => m.Score >= 0)
            .OrderByDescending(m => m.Score)
            .ThenBy(m => m.Item.Group)
            .ThenBy(m => m.Item.Label, StringComparer.OrdinalIgnoreCase)
            .ThenBy(m => m.Item.Label, StringComparer.Ordinal)
            .Select(m => m.Item)
            .ToList();
        Selected = keep is null ? 0 : Math.Max(0, _matches.IndexOf(keep));
        if (keep is null || !_matches.Contains(keep)) _chosen = false;
    }

    /// <summary>Moves the highlight, wrapping around at the ends.</summary>
    public void Move(int delta)
    {
        if (_matches.Count == 0) return;
        Selected = ((Selected + delta) % _matches.Count + _matches.Count) % _matches.Count;
        _chosen = true;
    }

    /// <summary>
    /// How well <paramref name="label"/> fits what's been typed: -1 for not at all. Typing "gc" finds GetComponent
    /// (initials of its words), "pos" finds Position and also WorldPosition.
    /// </summary>
    public static int Score(string label, string typed)
    {
        if (typed.Length == 0) return 0;
        if (label.StartsWith(typed, StringComparison.Ordinal)) return 1000 - Math.Min(label.Length - typed.Length, 100);
        if (label.StartsWith(typed, StringComparison.OrdinalIgnoreCase)) return 800 - Math.Min(label.Length - typed.Length, 100);
        if (MatchesInitials(label, typed)) return 600 - Math.Min(label.Length, 100);
        if (label.Contains(typed, StringComparison.OrdinalIgnoreCase)) return 400 - Math.Min(label.Length, 100);
        return -1;
    }

    /// <summary>"gc" → GetComponent, "ad" → AddDebug: each typed letter starts the next word (or continues the one before it).</summary>
    static bool MatchesInitials(string label, string typed)
    {
        var at = 0;
        for (var i = 0; i < label.Length && at < typed.Length; i++)
        {
            var startsWord = i == 0 || char.IsUpper(label[i]) && !char.IsUpper(label[i - 1]) || label[i - 1] == '_';
            if (char.ToLowerInvariant(label[i]) == char.ToLowerInvariant(typed[at]) && (startsWord || at > 0 && char.ToLowerInvariant(label[i - 1]) == char.ToLowerInvariant(typed[at - 1])))
                at++;
        }
        return at == typed.Length;
    }
}

public enum AssistKey { Up, Down, PageUp, PageDown, Enter, Tab, Escape }

/// <summary>
/// Drives the code editor's suggestions for one document: when to ask, what to do with answers that arrive late,
/// how typing narrows an open list, and what accepting one does. No drawing, so it works the same under a test as
/// on screen; the editor widget calls <see cref="Update"/> every frame and shows <see cref="Completion"/>,
/// <see cref="Signature"/> and <see cref="Tip"/> when they're set.
/// </summary>
/// <param name="provider">Looked up on every use, so a provider set after the editor opened still counts.</param>
/// <param name="background">Ask on another thread (always, except in tests that want answers at once).</param>
public sealed class CodeAssist(Func<ICodeIntelligence?> provider, bool background = true)
{
    public CompletionSession? Completion { get; private set; }
    public SignatureHelp? Signature { get; private set; }
    public QuickInfo? Tip { get; private set; }

    Task<CompletionList?>? _completion;
    bool _completionInvoked;
    Task<SignatureHelp?>? _signature;
    Task<QuickInfo?>? _hover;
    TextPosition? _hoverAt;
    int _lastVersion = -1;
    TextPosition _lastCursor;
    int _suppressVersion = -1;
    bool _warned;

    /// <summary>Whether anything is being asked, or shown (the editor keeps redrawing while so).</summary>
    public bool Busy => _completion is not null || _signature is not null || _hover is not null;

    bool Active(CodeDocument document) =>
        provider() is { } p && document.Path is { } path && document.Language == CodeLanguage.CSharp && p.Handles(path);

    /// <summary>Hides the suggestion list and signature help (the editor lost the keyboard); a hover tip stays, it doesn't need the keyboard.</summary>
    public void HideSuggestions()
    {
        Completion = null;
        Signature = null;
        _completion = null;
        _signature = null;
    }

    /// <summary>Takes answers that arrived, for an editor that doesn't have the keyboard (so <see cref="Update"/> isn't called).</summary>
    public void Receive(CodeDocument document)
    {
        if (Active(document)) Poll(document);
    }

    /// <summary>Hides everything.</summary>
    public void Reset()
    {
        Completion = null;
        Signature = null;
        Tip = null;
        _completion = null;
        _signature = null;
        _hover = null;
        _hoverAt = null;
    }

    /// <summary>
    /// Call once per frame after the document handled input. <paramref name="typed"/> is the last character typed this frame, if any;
    /// <paramref name="invoked"/> is the shortcut for "suggest now".
    /// </summary>
    public void Update(CodeDocument document, char? typed = null, bool invoked = false)
    {
        if (!Active(document))
        {
            if (Completion is not null || Signature is not null || Tip is not null) Reset();
            return;
        }

        Poll(document);

        var changed = document.Version != _lastVersion;
        var moved = document.Cursor != _lastCursor;
        _lastVersion = document.Version;
        _lastCursor = document.Cursor;
        if (!changed && !moved && !invoked) return;
        if (changed) ClearHover();

        if (Completion is not null && !Narrow(document, Completion))
            Completion = null;

        if (invoked)
        {
            Trigger(document, invoked: true);
            RequestSignature(document);
            return;
        }

        if (changed && document.Version != _suppressVersion)
        {
            if (typed == '.') Trigger(document);
            else if (typed is { } c && IsWordStart(c) && Completion is null && !AtWordMiddle(document)) Trigger(document);

            if (typed is '(' or ',' or ')' || Signature is not null) RequestSignature(document);
        }
        else if (moved && Signature is not null) RequestSignature(document);
    }

    /// <summary>A key the editor would otherwise handle itself; true when the open list took it.</summary>
    public bool HandleKey(CodeDocument document, AssistKey key)
    {
        if (Completion is not { } session)
        {
            if (key == AssistKey.Escape && (Signature is not null || Tip is not null)) { Signature = null; Tip = null; return true; }
            return false;
        }
        switch (key)
        {
            case AssistKey.Up: session.Move(-1); return true;
            case AssistKey.Down: session.Move(1); return true;
            case AssistKey.PageUp: session.Move(-8); return true;
            case AssistKey.PageDown: session.Move(8); return true;
            case AssistKey.Enter or AssistKey.Tab: Accept(document); return true;
            case AssistKey.Escape: Completion = null; return true;
        }
        return false;
    }

    /// <summary>Puts the highlighted item in the text, in place of the word typed so far.</summary>
    public void Accept(CodeDocument document, int? index = null)
    {
        if (Completion is not { } session) return;
        if (index is { } i && i >= 0 && i < session.Matches.Count)
            while (session.Selected != i) session.Move(1);
        var item = session.Current;
        var start = session.Start;
        var end = document.Cursor;
        Completion = null;
        if (item is null) return;

        document.SetCursor(start);
        document.SetCursor(end, extendSelection: true);
        document.Paste(item.InsertText);
        _suppressVersion = document.Version;
        _lastVersion = document.Version;
        _lastCursor = document.Cursor;
    }

    // ---------------------------------------------------------------- hover

    /// <summary>The mouse rested over <paramref name="position"/>: look for something to say about it. Null hides the tip.</summary>
    public void Hover(CodeDocument document, TextPosition? position)
    {
        if (position is null || !Active(document)) { ClearHover(); return; }
        if (position == _hoverAt) return;
        _hoverAt = position;
        var path = document.Path!;
        var text = document.Text;
        var at = position.Value;
        var codeIntelligence = provider()!;
        _hover = Ask(() => codeIntelligence.Hover(path, text, at));
        if (!background) Poll(document);
    }

    public void ClearHover()
    {
        Tip = null;
        _hover = null;
        _hoverAt = null;
    }

    /// <summary>Whether <paramref name="position"/> is on what the current tip is about.</summary>
    public bool OverTip(TextPosition position) => Tip is { } tip && position >= tip.Start && position < tip.End;

    // ---------------------------------------------------------------- asking

    void Trigger(CodeDocument document, bool invoked = false)
    {
        _completionInvoked = invoked;
        var path = document.Path!;
        var text = document.Text;
        var at = document.Cursor;
        var codeIntelligence = provider()!;
        _completion = Ask(() => codeIntelligence.Complete(path, text, at));
        if (!background) Poll(document);
    }

    void RequestSignature(CodeDocument document)
    {
        var path = document.Path!;
        var text = document.Text;
        var at = document.Cursor;
        var codeIntelligence = provider()!;
        _signature = Ask(() => codeIntelligence.Signature(path, text, at));
        if (!background) Poll(document);
    }

    Task<T?> Ask<T>(Func<T?> question) where T : class
    {
        T? Safe()
        {
            try { return question(); }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                if (!_warned)
                {
                    _warned = true;
                    Log.Warning($"Code suggestions failed: {e.Message}");
                }
                return null;
            }
        }
        return background ? Task.Run(Safe) : Task.FromResult(Safe());
    }

    /// <summary>Takes answers that have arrived, as long as they still fit what's on screen.</summary>
    void Poll(CodeDocument document)
    {
        if (_completion is { IsCompleted: true } completed)
        {
            _completion = null;
            Completion = completed.IsCompletedSuccessfully ? Open(document, completed.Result, _completionInvoked) : null;
        }
        if (_signature is { IsCompleted: true } signature)
        {
            _signature = null;
            Signature = signature.IsCompletedSuccessfully ? signature.Result : null;
        }
        if (_hover is { IsCompleted: true } hover)
        {
            _hover = null;
            Tip = hover.IsCompletedSuccessfully ? hover.Result : null;
        }
    }

    /// <summary>A list that arrived while typing went on: it applies if the word it was for is still the one at the caret.</summary>
    static CompletionSession? Open(CodeDocument document, CompletionList? list, bool invoked)
    {
        if (list is null || list.Items.Count == 0) return null;
        var session = new CompletionSession(list, invoked);
        return Narrow(document, session) ? session : null;
    }

    /// <summary>Filters the list by what's now typed after its start. False when it no longer applies (moved away, or nothing fits).</summary>
    static bool Narrow(CodeDocument document, CompletionSession session)
    {
        var cursor = document.Cursor;
        var start = session.Start;
        if (cursor.Line != start.Line || cursor.Column < start.Column || cursor.Line >= document.LineCount) return false;
        var line = document.Lines[cursor.Line];
        if (cursor.Column > line.Length || start.Column > line.Length) return false;
        var typed = line[start.Column..cursor.Column];
        if (!typed.All(IsWordChar)) return false;
        // Emptied the word again: done, unless it's a member list (after a dot) or was asked for.
        if (typed.Length == 0 && !session.KeepWhenEmpty && !(start.Column > 0 && line[start.Column - 1] == '.')) return false;
        session.Filter(typed);
        if (session.Matches.Count == 0) return false;
        // Typed the whole word already: nothing left to complete.
        return !(session.Matches.Count == 1 && session.Matches[0].Label == typed);
    }

    static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';
    static bool IsWordStart(char c) => char.IsLetter(c) || c == '_';

    /// <summary>Whether the caret is inside a word that continues to its right (editing, not writing something new).</summary>
    static bool AtWordMiddle(CodeDocument document)
    {
        var cursor = document.Cursor;
        var line = document.Lines[cursor.Line];
        return cursor.Column < line.Length && IsWordChar(line[cursor.Column]);
    }
}
