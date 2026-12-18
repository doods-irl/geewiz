using System.Numerics;
using Geewiz.Core;
using Geewiz.Editor.Text;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// Open text documents, shared by everything that edits files (the Code window and the Inspector), so the
/// same file shows the same edits wherever it's open.
/// </summary>
public static class CodeDocuments
{
    static readonly Dictionary<string, CodeDocument> Open = new(StringComparer.Ordinal);

    public static bool FormatOnSave { get; set; }
    public static IReadOnlyCollection<CodeDocument> All => Open.Values;

    /// <summary>The document for a file, loading it the first time. Null (and logged) if it can't be read.</summary>
    public static CodeDocument? Get(string path)
    {
        path = System.IO.Path.GetFullPath(path);
        if (Open.TryGetValue(path, out var document)) return document;
        try
        {
            return Open[path] = CodeDocument.Load(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Error($"Couldn't open {path}: {e.Message}");
            return null;
        }
    }

    /// <summary>Saves a document and logs the result. Saved scripts recompile and hot reload on their own.</summary>
    public static bool Save(CodeDocument document)
    {
        ScriptFormatting.BeforeSave(document);
        if (document.Save(out var error))
        {
            Log.Info($"Saved {System.IO.Path.GetFileName(document.Path)}");
            return true;
        }
        Log.Error($"Couldn't save {document.Path}: {error}");
        return false;
    }

    public static void SaveAll()
    {
        foreach (var document in Open.Values.Where(d => d.IsDirty)) Save(document);
    }

    /// <summary>Drops a document that nothing shows any more (unsaved edits are kept until saved).</summary>
    public static void Forget(CodeDocument document)
    {
        if (!document.IsDirty && document.Path is { } path) Open.Remove(path);
    }

    /// <summary>Saves everything and forgets all documents (e.g. when the project changes).</summary>
    public static void SaveAndClear()
    {
        SaveAll();
        Open.Clear();
    }

    /// <summary>Picks up changes made to open files by other programs (only for documents without unsaved edits).</summary>
    public static void ReloadChangedFiles()
    {
        foreach (var document in Open.Values) document.ReloadIfChangedOnDisk();
    }
}

/// <summary>Saves open documents when the editor quits or the project changes, so edits are never lost.</summary>
public sealed class CodeDocumentsLifecycle : IEditorExtension
{
    public void OnLoad(IEditorContext editor)
    {
        editor.Events.Quitting += CodeDocuments.SaveAll;
        editor.Project.Changed += CodeDocuments.SaveAndClear;
    }
}

/// <summary>
/// A VS Code-style tabbed code window: one tab per open file, a breadcrumb, the editor, and a blue status bar
/// (cursor position, indentation, encoding, line endings, language). Floats over the editor by default and can
/// be docked like any panel.
/// </summary>
[Panel("Code", Id = "geewiz.code", Zone = DockZone.Floating, MenuOrder = 15, Width = 920, Height = 640)]
public sealed class CodePanel : EditorPanel
{
    static readonly Vector4 StatusBarBlue = new(0f, 0.478f, 0.8f, 1f); // VS Code's #007ACC
    static readonly TimeSpan DiskCheckInterval = TimeSpan.FromSeconds(1);

    [Persist] List<string> _files = [];
    [Persist] int _selected;

    readonly ScriptTools _tools = new();
    int _confirmClose = -1;
    DateTime _lastDiskCheck;
    readonly Stack<CodeLocation> _history = new();
    Task<CodeLocation?>? _pending;
    CodeLocation? _from;
    int _version;

    void Jump(CodeLocation destination)
    {
        if (!File.Exists(destination.Path)) { Log.Warning("Definition file no longer exists."); return; }
        Show(destination.Path);
        CodeDocuments.Get(destination.Path)?.GoTo(destination.Position.Line + 1, destination.Position.Column + 1);
    }

    /// <summary>Opens a file in the Code window (opening the window if needed) at a 1-based line and column.</summary>
    public static void Open(IEditorContext editor, string path, int line = 1, int column = 1)
    {
        if (editor.Panels.Open("geewiz.code") is not CodePanel panel) return;
        panel.Show(path, line, column);
    }

    /// <summary>A file was shown in a Code window (full path): the editor keeps a list of recent files from it.</summary>
    public static event Action<string>? Shown;

    /// <summary>The file the Code window shows now (full path), or null: what the palette's ":42" goes to a line of.</summary>
    public static string? ActiveFile { get; private set; }

    public void Show(string path, int line = 1, int column = 1)
    {
        path = System.IO.Path.GetFullPath(path);
        if (CodeDocuments.Get(path) is not { } document) return;
        Shown?.Invoke(path);
        var index = _files.IndexOf(path);
        if (index < 0)
        {
            _files.Add(path);
            index = _files.Count - 1;
        }
        _selected = index;
        _confirmClose = -1;
        if (line > 1 || column > 1) document.GoTo(line, column);
        document.FocusRequested = true;
    }

    protected override void OnOpen() => _files.RemoveAll(f => !File.Exists(f)); // restored tabs whose files are gone

    protected override void OnGui(Gui gui)
    {
        if (DateTime.UtcNow - _lastDiskCheck > DiskCheckInterval)
        {
            _lastDiskCheck = DateTime.UtcNow;
            CodeDocuments.ReloadChangedFiles();
        }

        if (_files.Count == 0)
        {
            gui.Space();
            gui.Paragraph("No files open. Double-click a script in the Project panel, or select a file and use Open in Code Window in the Inspector.", TextTone.Muted);
            return;
        }

        var documents = _files.Select(CodeDocuments.Get).ToList();
        var tabs = _files.Select((f, i) => new Tab(System.IO.Path.GetFileName(f), documents[i]?.IsDirty ?? false, f)).ToList();
        _selected = Math.Clamp(_selected, 0, _files.Count - 1);
        var closed = gui.Tabs("##files", tabs, ref _selected);
        if (closed >= 0) RequestClose(closed, documents[closed]);
        if (_files.Count == 0 || _selected >= _files.Count) return;

        var document = CodeDocuments.Get(_files[_selected]);
        ActiveFile = document?.Path;
        if (document is null)
        {
            gui.Text("This file can't be read.", TextTone.Error);
            return;
        }

        if (_confirmClose >= 0 && _confirmClose < _files.Count) DrawCloseConfirmation(gui);

        if (_pending is { IsCompleted: true } done)
        {
            _pending = null;
            if (done.IsFaulted) Log.Warning($"Could not locate definition. {done.Exception?.GetBaseException().Message}");
            else if (_from is { } from && from.Path == document.Path && _version == document.Version && from.Position == document.Cursor)
            {
                if (done.Result is { } destination) { _history.Push(from); Jump(destination); return; }
                Log.Info("No project source definition at this position.");
            }
        }
        bool requested = false;
        if (_history.Count > 0)
        {
            if (gui.Button("Back##code")) { Jump(_history.Pop()); return; }
            gui.SameLine();
        }
        if (document.Path!.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
        {
            requested = gui.Button(_pending == null ? "Definition (F12)" : "Looking up…");
            gui.SameLine();
        }
        gui.Text(Breadcrumb(document.Path!), TextTone.Muted);
        if (_tools.Draw(gui,document,path => Show(path))) return;
        var statusHeight = 24f;
        var area = gui.AvailableSize;
        gui.CodeEditor("##editor", document, new Vector2(area.X, MathF.Max(60, area.Y - statusHeight - 4)), () => CodeDocuments.Save(document));
        if ((requested || document.DefinitionRequested) && _pending == null && CodeIntelligence.Provider is { } provider)
        {
            var origin = new CodeLocation(document.Path!, document.Cursor);
            var text = document.Text;
            _from = origin;
            _version = document.Version;
            _pending = Task.Run(() => provider.Definition(origin.Path, text, origin.Position));
        }
        document.DefinitionRequested = false;
        DrawStatusBar(gui, document, statusHeight);
        HandleWindowRequest(document);
    }

    /// <summary>The files closed in this window, newest last: Cmd/Ctrl+Shift+T opens them again.</summary>
    readonly List<string> _closedFiles = [];

    /// <summary>The tab keys the editor passed on (it has the keyboard): switch tab, close it, reopen the last closed.</summary>
    void HandleWindowRequest(CodeDocument document)
    {
        var request = document.WindowRequest;
        document.WindowRequest = CodeWindowRequest.None;
        switch (request)
        {
            case CodeWindowRequest.NextTab when _files.Count > 1:
                _selected = (_selected + 1) % _files.Count;
                Focus();
                break;
            case CodeWindowRequest.PreviousTab when _files.Count > 1:
                _selected = (_selected - 1 + _files.Count) % _files.Count;
                Focus();
                break;
            case CodeWindowRequest.CloseTab:
                RequestClose(_selected, document);
                break;
            case CodeWindowRequest.ReopenTab:
                while (_closedFiles.Count > 0)
                {
                    var path = _closedFiles[^1];
                    _closedFiles.RemoveAt(_closedFiles.Count - 1);
                    if (!File.Exists(path)) continue;
                    Show(path);
                    break;
                }
                break;
        }
    }

    /// <summary>The selected tab's text gets the keyboard (after switching tabs from the keyboard).</summary>
    void Focus()
    {
        if (_selected < _files.Count && CodeDocuments.Get(_files[_selected]) is { } shown) shown.FocusRequested = true;
    }

    string Breadcrumb(string path)
    {
        var root = Editor.Project.Root;
        var relative = root is not null && path.StartsWith(root, StringComparison.Ordinal) ? System.IO.Path.GetRelativePath(root, path) : path;
        return string.Join("  ›  ", relative.Split(System.IO.Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries));
    }

    void DrawStatusBar(Gui gui, CodeDocument document, float height)
    {
        using var bar = gui.ColoredArea("##status", StatusBarBlue, height);
        var state = document.IsDirty ? "●  Unsaved (Cmd+S to save)" : "Saved";
        gui.Text(state);
        gui.SameLine();
        var details = $"Ln {document.Cursor.Line + 1}, Col {document.Cursor.Column + 1}" +
                      (document.HasSelection ? $" ({document.SelectedText.Length} selected)" : "") +
                      $"     Spaces: {CodeDocument.IndentSize}     UTF-8     {document.LineEndings}     {CodeLanguages.DisplayName(document.Language)}";
        gui.Text($"     {details}");
        // The file's errors as you type: how many (F8 goes to the next), and what the one under the cursor says.
        if (document.Errors.Count > 0)
        {
            gui.SameLine();
            var here = document.Errors.FirstOrDefault(e => e.Start.Line == document.Cursor.Line
                && document.Cursor.Column >= e.Start.Column && document.Cursor.Column <= e.Start.Column + Math.Max(e.Length, 1));
            var count = $"     {document.Errors.Count} error{(document.Errors.Count == 1 ? "" : "s")} (F8)";
            gui.Text(here is null ? count : $"{count}:  {here.Message}");
        }
    }

    void RequestClose(int index, CodeDocument? document)
    {
        if (document is { IsDirty: true })
        {
            _confirmClose = index; // ask first, like VS Code
            _selected = index;
            return;
        }
        Close(index);
    }

    void DrawCloseConfirmation(Gui gui)
    {
        var path = _files[_confirmClose];
        var document = CodeDocuments.Get(path);
        gui.Text($"Save changes to {System.IO.Path.GetFileName(path)} before closing?", TextTone.Warning);
        gui.SameLine();
        if (gui.Button("Save") && document is not null && CodeDocuments.Save(document)) Close(_confirmClose);
        gui.SameLine();
        if (gui.Button("Don't Save"))
        {
            if (document is not null)
            {
                document.Revert(); // back to what's on disk
                CodeDocuments.Forget(document);
            }
            Close(_confirmClose);
        }
        gui.SameLine();
        if (gui.Button("Cancel")) _confirmClose = -1;
    }

    void Close(int index)
    {
        if (index < 0 || index >= _files.Count) return;
        var path = _files[index];
        _files.RemoveAt(index);
        _closedFiles.Remove(path);
        _closedFiles.Add(path);
        if (CodeDocuments.Get(path) is { } document) CodeDocuments.Forget(document);
        if (_selected >= index && _selected > 0) _selected--;
        _confirmClose = -1;
    }
}
