using Geewiz.Editor.Text;

namespace Geewiz.Editor.Builtins;

sealed class ScriptTools
{
    CodeDocument? _current;
    int _version;
    DateTime? _compiled;
    long _due;
    Task<IReadOnlyList<LiveError>>? _check;
    Task<RenamePlan>? _work;
    RenamePlan? _plan;
    TextPosition? _symbol;
    string _name = "", _notice = "";

    public bool Draw(Gui gui, CodeDocument doc, Action<string> show)
    {
        if (doc.Path is not { } path || !path.EndsWith(".cs",StringComparison.OrdinalIgnoreCase)
            || CodeIntelligence.Provider is not { } provider || !provider.Handles(path)) return false;
        var compiled = provider.LastCompilation(path);
        if (_current != doc || _version != doc.Version || _compiled != compiled)
        {
            _compiled = compiled;
            if (_current != null) _current.Errors = [];
            _current = doc;
            _version = doc.Version;
            _due = Environment.TickCount64 + 320;
            _symbol = null;
            _plan = null;
            _work = null;
            _notice = "";
        }
        if (_check is { IsCompleted:true } check)
        {
            _check = null;
            if (check.IsFaulted) _notice = check.Exception!.GetBaseException().Message;
            else if (_due == long.MaxValue) doc.Errors = check.Result;
        }
        if (_check == null && Environment.TickCount64 >= _due)
        {
            var snapshot = doc.Text;
            _due = long.MaxValue;
            _check = Task.Run(() => provider.Errors(path,snapshot));
        }
        if (gui.Button("Rename (F2)") || doc.RenameRequested)
        {
            _symbol = doc.Cursor;
            _name = "";
            _work = null;
            _plan = null;
            _notice = "";
        }
        doc.RenameRequested = false;
        if (doc.Errors.Count > 0)
        {
            gui.SameLine();
            if (gui.Button($"Next error ({doc.Errors.Count})"))
                doc.SetCursor((doc.Errors.FirstOrDefault(e=>e.Start > doc.Cursor) ?? doc.Errors[0]).Start);
            var issue = doc.Errors.FirstOrDefault(e=>e.Start.Line == doc.Cursor.Line) ?? doc.Errors[0];
            gui.Paragraph($"Line {issue.Start.Line+1} · {issue.Message}",TextTone.Error);
        }
        if (_symbol is { } position)
        {
            if (gui.TextField("New name",ref _name,128)) { _plan = null; _work = null; }
            if (_work is {IsCompleted:true} done)
            {
                _work = null;
                _plan = done.IsFaulted ? new(done.Exception!.GetBaseException().Message,[]) : done.Result;
            }
            if (_work == null && gui.Button("Preview rename"))
            {
                string name = _name.Trim(), text = doc.Text;
                _work = Task.Run(() => provider.Rename(path,text,position,name));
                _plan = null;
                _notice = "";
            }
            else if (_work != null) gui.Text("Checking references…");
            gui.SameLine();
            if (gui.Button("Cancel rename")) { _symbol = null; _plan = null; _work = null; }
            if (_plan is { } plan)
            {
                gui.Paragraph(plan.Message);
                if (plan.Changes.Count > 0)
                {
                    using (gui.ScrollArea("##rename",Math.Min(125,plan.Changes.Count*25+6)))
                        foreach (var edit in plan.Changes) gui.Text($"{edit.Count} · {edit.Path}");
                    gui.Paragraph("Review string callbacks and serialized references separately. Undo and save per tab.");
                    if (gui.Button("Apply to open buffers"))
                    {
                        var targets = plan.Changes.Select(c=>(Edit:c,Doc:CodeDocuments.Get(c.Path))).ToArray();
                        CodeDocuments.ReloadChangedFiles();
                        if (targets.Any(x=>x.Doc == null || x.Doc.Text != x.Edit.Before.Replace("\r\n","\n") ||
                            !File.Exists(x.Edit.Path) || x.Doc.ChangedOnDisk || (x.Doc!=doc && x.Doc.IsDirty)))
                            _notice = "Scripts changed. Save other tabs and preview again.";
                        else
                        {
                            foreach (var (edit, target) in targets)
                            {
                                var cursor = target!.Cursor;
                                target.SelectAll();
                                target.Paste(edit.After.Replace("\r\n","\n"));
                                target.SetCursor(cursor);
                                show(edit.Path);
                            }
                            show(path);
                            _symbol = null;
                            _plan = null;
                            return true;
                        }
                    }
                }
            }
        }
        if (_notice != "") gui.Paragraph(_notice,TextTone.Warning);
        return false;
    }
}
