namespace Geewiz.Editor.Text;

public sealed partial class CodeDocument
{
    readonly List<TextRange> _extra = [];
    public IReadOnlyList<TextRange> ExtraCursors => _extra;

    public void AddCursor(TextPosition p)
    {
        p = Clamp(p);
        if (p >= Selection.Start && p <= Selection.End) return;
        int i = _extra.FindIndex(r=>p >= r.Start && p <= r.End);
        if (i >= 0) { _extra.RemoveAt(i); return; }
        _extra.Add(new(p,p));
    }

    public void AddVerticalCursor(int delta)
    {
        var next = Cursor with { Line=Cursor.Line + delta };
        if (next.Line < 0 || next.Line >= LineCount) return;
        next = Clamp(next);
        if (_extra.Any(r=>next >= r.Start && next <= r.End)) return;
        _extra.Add(new(Selection.Start,Selection.End));
        Cursor=next;
        Anchor=null;
        ScrollToCursorRequested=true;
    }

    public void AddNextOccurrence()
    {
        if (!HasSelection) { SelectWord(Cursor); return; }
        var (a,b) = Selection;
        if (a.Line != b.Line) return;
        var matches = FindMatches(SelectedText,new(MatchCase:true));
        foreach (var m in matches.OrderBy(m=>m.Start < b))
        {
            if ((m.Start < b && m.End > a) || _extra.Any(r=>m.Start<r.End && m.End>r.Start)) continue;
            _extra.Add(new(a,b));
            Anchor=m.Start;
            Cursor=m.End;
            ScrollToCursorRequested=true;
            return;
        }
    }

    // Calculate every edit against the same buffer. One checkpoint covers all carets.
    bool MultiEdit(string replacement,int erase=0)
    {
        if (_extra.Count == 0) return false;
        replacement = replacement.Replace("\r\n","\n");
        var starts = new int[LineCount];
        for (int i=1;i<starts.Length;i++) starts[i]=starts[i-1]+_lines[i-1].Length+1;
        int At(TextPosition p)=>starts[p.Line]+p.Column;
        var before = Text;
        var edits = _extra.Append(new(Selection.Start,Selection.End)).Select(r=>
        {
            int a=At(r.Start), b=At(r.End);
            if (a==b && erase<0) a=Math.Max(0,a-1);
            else if (a==b && erase>0) b=Math.Min(before.Length,b+1);
            return (a,b,primary:r.End==Selection.End);
        }).OrderBy(e=>e.a).ToList();
        var text = new System.Text.StringBuilder();
        int prev=0, primary=0;
        var ends = new HashSet<int>();
        foreach (var e in edits)
        {
            if (e.a < prev) { if (e.primary) primary=text.Length; continue; }
            text.Append(before,prev,e.a-prev).Append(replacement);
            ends.Add(text.Length);
            if (e.primary) primary=text.Length;
            prev=e.b;
        }
        text.Append(before,prev,before.Length-prev);
        Checkpoint();
        var newline=_newline;
        SetText(text.ToString(),resetHistory:false);
        _newline=newline;
        _extra.Clear();
        int line=0,offset=0;
        foreach (int end in ends.Order())
        {
            while (line+1<LineCount && end>offset+_lines[line].Length) offset+=_lines[line++].Length+1;
            var pos=new TextPosition(line,end-offset);
            if (end==primary) Cursor=pos;
            else _extra.Add(new(pos,pos));
        }
        ScrollToCursorRequested=true;
        return true;
    }

    public bool ExpandSnippet()
    {
        if (Language!=CodeLanguage.CSharp || HasSelection || _extra.Count>0) return false;
        var line=_lines[Cursor.Line];
        if (Cursor.Column!=line.Length) return false;
        var indent=Indentation(line);
        var header=line.Trim() switch
        {
            "update"=>"void Update()",
            "start"=>"void Start()",
            "for"=>"for (int i = 0; i < 10; i++)",
            _=>null
        };
        if (header==null) return false;
        var row=Cursor.Line;
        Anchor=new(row,indent.Length);
        Paste($"{header}\n{indent}{{\n{indent}    \n{indent}}}");
        SetCursor(new(row+2,indent.Length+4));
        return true;
    }
}
