namespace Geewiz.Editor.Text;

/// <summary>Maps source lines to visible rows without changing any text offsets.</summary>
public sealed class CodeFolds
{
    readonly Dictionary<int,int> _ends = [];
    readonly HashSet<int> _closed = [];
    readonly List<int> _lines = [];
    int[] _rows = [];
    public int Count => _lines.Count;
    public bool CanFold(int line) => _ends.ContainsKey(line);
    public bool Closed(int line) => _closed.Contains(line);
    public int Row(int line) => (uint)line < (uint)_rows.Length ? _rows[line] : -1;
    public int Line(int row) => _lines[Math.Clamp(row,0,Count-1)];

    public void Update(IReadOnlyList<string> lines, List<Token>[] tokens)
    {
        var stack = new Stack<int>();
        _ends.Clear();
        for (int i=0; i<lines.Count; i++)
            foreach (var token in tokens[i])
            {
                if (token.Kind != TokenKind.Punctuation) continue;
                char ch = lines[i][token.Start];
                if (ch == '{') stack.Push(i);
                if (ch == '}' && stack.TryPop(out int start) && i > start) _ends[start] = i;
            }
        _closed.RemoveWhere(i=>!CanFold(i));
        if (_rows.Length != lines.Count) _rows=new int[lines.Count];
        Map();
    }

    public int FoldAt(int line, bool close)
    {
        for (int start=line; start>=0; start--)
        {
            if (!_ends.TryGetValue(start,out int end) || end<line || Closed(start)==close) continue;
            Toggle(start);
            return start;
        }
        return line;
    }

    public void Toggle(int line)
    {
        if (!CanFold(line)) return;
        if (!_closed.Remove(line)) _closed.Add(line);
        Map();
    }

    public void Reveal(int line)
    {
        if (Row(line) < 0 && _closed.RemoveWhere(i=>i < line && _ends[i] >= line)>0) Map();
    }

    void Map()
    {
        _lines.Clear();
        Array.Fill(_rows,-1);
        for (int i=0;i<_rows.Length;i++)
        {
            _rows[i]=_lines.Count;
            _lines.Add(i);
            if (_closed.Contains(i)) i=_ends[i];
        }
    }
}
