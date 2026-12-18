namespace Geewiz.Editor.Text;

/// <summary>
/// Highlighting that keeps up with typing in long files: after an edit, only the lines from the first one that changed are
/// highlighted again, and only until a line starts in the same state (inside a comment or not, and so on) as it did before;
/// every line after that keeps its tokens. Typing a letter in a 6,000-line file re-highlights one line, not 6,000.
/// </summary>
public sealed class HighlightCache
{
    string[] _lines = [];
    SyntaxHighlighter.LineState[] _states = []; // the state each line starts in
    List<Token>[] _tokens = [];
    CodeLanguage? _language;

    /// <summary>The tokens of every line, as of the last <see cref="Update"/>.</summary>
    public IReadOnlyList<List<Token>> Tokens => _tokens;

    /// <summary>
    /// What the last <see cref="Update"/> changed: lines before <c>First</c> kept their tokens and so did the last <c>Kept</c>
    /// lines (which were also the last <c>Kept</c> lines before). Lines in between were highlighted again.
    /// </summary>
    public (int First, int Kept) Changed { get; private set; }

    /// <summary>How many lines the last update highlighted (for tests and profiling).</summary>
    public int Highlighted { get; private set; }

    public List<Token>[] Update(CodeLanguage language, IReadOnlyList<string> lines)
    {
        var count = lines.Count;
        if (_language != language)
        {
            _language = language;
            _lines = [];
            _states = [];
            _tokens = [];
        }

        // Unchanged lines at the start and the end (an edit leaves untouched lines as the very same strings, so this is mostly reference checks).
        var oldCount = _lines.Length;
        var prefix = 0;
        while (prefix < count && prefix < oldCount && Same(_lines[prefix], lines[prefix])) prefix++;
        var suffix = 0;
        while (suffix < count - prefix && suffix < oldCount - prefix && Same(_lines[oldCount - 1 - suffix], lines[count - 1 - suffix])) suffix++;

        var tokens = new List<Token>[count];
        var states = new SyntaxHighlighter.LineState[count];
        var text = new string[count];
        Array.Copy(_tokens, tokens, prefix);
        Array.Copy(_states, states, prefix);
        for (var i = 0; i < prefix; i++) text[i] = lines[i];

        var state = prefix < oldCount && prefix < count ? _states[prefix] : prefix == 0 ? SyntaxHighlighter.LineState.Normal : NextState(prefix - 1);
        var highlighted = 0;
        var line = prefix;
        for (; line < count; line++)
        {
            // In the unchanged tail and starting as it did before: everything from here on is as it was.
            var old = line - (count - oldCount);
            if (line >= count - suffix && old < oldCount && old >= 0 && _states[old] == state) break;
            states[line] = state;
            text[line] = lines[line];
            tokens[line] = SyntaxHighlighter.Tokenize(language, lines[line], ref state);
            highlighted++;
        }
        var kept = count - line;
        if (kept > 0)
        {
            var from = oldCount - kept;
            Array.Copy(_tokens, from, tokens, line, kept);
            Array.Copy(_states, from, states, line, kept);
            for (var i = line; i < count; i++) text[i] = lines[i];
        }
        else _trailing = state;

        _tokens = tokens;
        _states = states;
        _lines = text;
        Changed = (prefix, kept);
        Highlighted = highlighted;
        return tokens;

        SyntaxHighlighter.LineState NextState(int i) => i + 1 < _states.Length ? _states[i + 1] : _trailing;
    }

    SyntaxHighlighter.LineState _trailing; // the state after the last line, for text added at the end

    static bool Same(string a, string b) => ReferenceEquals(a, b) || a == b;
}
