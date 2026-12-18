namespace Geewiz.Editor.Builtins;

sealed class ProjectRepairTools
{
    ProjectRepairs.Batch? _plan, _restore;
    readonly HashSet<string> _selected = [];
    readonly List<string> _skipped = [];
    string? _missing;
    string[] _options = [];
    int _choice;
    string _filter = "", _notice = "";
    bool _failed;

    void Preview(string root, string? missing = null, string? replacement = null)
    {
        _plan = null;
        _selected.Clear();
        _skipped.Clear();
        _failed = false;
        _plan = ProjectRepairs.Preview(root,_skipped,missing,replacement);
        _notice = _plan.Files.Length == 0 ? "No matching repairs in saved files." : "";
    }

    public void Relink(string root,string missing)
    {
        _plan = null;
        _missing = missing;
        _options = [];
        _choice = 0;
        _filter = "";
        _notice = "";
        _skipped.Clear();
        try { _options = ProjectRepairs.Candidates(root,missing); }
        catch (Exception e) { Fail(e); }
    }

    void Fail(Exception e) { _notice = e.Message; _failed = true; }

    public bool Draw(Gui gui,IEditorContext editor,string root)
    {
        try
        {
            if (gui.Button("Preview project repairs"))
            {
                _missing = null;
                Preview(root);
            }
            gui.Tooltip("Check saved scenes and base prefabs. Choose the files to change before writing.");
            if (_missing != null)
            {
                gui.Paragraph($"Replace missing asset · {_missing}");
                if (gui.SearchField("##findAsset",ref _filter,"Filter replacement paths")) { _choice = 0; _plan = null; }
                var choices = _options.Where(p=>p.Contains(_filter,StringComparison.OrdinalIgnoreCase)).ToArray();
                if (choices.Length == 0) gui.Text("No matching assets with that extension.");
                else
                {
                    if (gui.Dropdown("Replacement",ref _choice,choices)) _plan = null;
                    if (gui.Button("Preview relink")) Preview(root,_missing,choices[_choice]);
                }
                if (gui.Button("Cancel relink")) { _missing = null; _plan = null; _skipped.Clear(); }
            }
            if (_skipped.Count > 0 && gui.Section($"Skipped files ({_skipped.Count})",defaultOpen:false))
                foreach (var warning in _skipped) gui.Paragraph(warning,TextTone.Warning);
            bool blocked = editor.Scenes.HasUnsavedChanges;
            if ((_plan != null || _restore != null) && blocked)
                gui.Paragraph("Save the open scene before changing files on disk.",TextTone.Warning);
            if (_plan is { Files.Length: >0 } plan)
            {
                gui.Paragraph($"{plan.Files.Length} files · Changes write to disk with backups. Reloading the open scene clears its undo history.");
                if (gui.Button("Select all files")) _selected.UnionWith(plan.Files.Select(c=>c.File));
                gui.SameLine();
                if (gui.Button("Clear files")) _selected.Clear();
                using (gui.ScrollArea("##batch",200))
                {
                    foreach (var c in plan.Files)
                    {
                        bool selected = _selected.Contains(c.File);
                        if (gui.Toggle(c.File,ref selected))
                        {
                            if (selected) _selected.Add(c.File);
                            else _selected.Remove(c.File);
                        }
                        using var indent = gui.Indent();
                        foreach (var line in c.Details) gui.Paragraph(line,TextTone.Muted);
                    }
                }
                if (!blocked && _selected.Count > 0 && gui.Button($"Back up and apply ({_selected.Count} files)"))
                    return Write(editor,plan with { Files=plan.Files.Where(c=>_selected.Contains(c.File)).ToArray() },false);
                if (gui.Button("Dismiss preview")) _plan = null;
            }
            if (_restore != null && !blocked && gui.Button($"Restore last batch ({_restore.Files.Length} files)"))
                return Write(editor,_restore,true);
        }
        catch (Exception e) { Fail(e); }
        if (_notice != "") gui.Paragraph(_notice,_failed ? TextTone.Error : TextTone.Muted);
        return false;
    }

    bool Write(IEditorContext editor,ProjectRepairs.Batch plan,bool restore)
    {
        var (folder,reverse) = ProjectRepairs.Commit(plan);
        _restore = restore ? null : reverse;
        _plan = null;
        _missing = null;
        _skipped.Clear();
        _failed = false;
        _notice = $"{(restore ? "Restored" : "Applied")} {plan.Files.Length} files. Backup saved in {folder}";
        CodeDocuments.ReloadChangedFiles();
        if (plan.Files.Any(c=>c.File == editor.Scenes.Path) && !editor.Scenes.ReloadSaved())
            Fail(new IOException($"Files updated. Reopen the scene before editing. Backup in {folder}"));
        return true;
    }
}
