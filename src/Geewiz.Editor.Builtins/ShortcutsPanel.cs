namespace Geewiz.Editor.Builtins;

/// <summary>
/// Help > Keyboard Shortcuts: every command that has a key (from the menus, panels and extensions, as they are now), and the code
/// editor's own keys, searchable by name or key.
/// </summary>
[Panel("Keyboard Shortcuts", Id = "geewiz.shortcuts", Zone = DockZone.Floating, Menu = "Help/Keyboard Shortcuts", MenuOrder = 5, Width = 560, Height = 560)]
public sealed class ShortcutsPanel : EditorPanel
{
    string _filter = "";
    static readonly bool Mac = OperatingSystem.IsMacOS();

    /// <summary>The code editor's keys (it handles them itself, so they aren't commands). "Primary" is Cmd on a Mac, Ctrl elsewhere.</summary>
    public static readonly (string Keys, string What)[] CodeEditorKeys =
    [
        ("Primary+S", "Save the file (scripts hot reload)"),
        ("Primary+Z / Primary+Shift+Z", "Undo / redo"),
        ("Primary+F", "Find (Enter / Shift+Enter or F3 / Shift+F3: next / previous)"),
        ("Primary+H", "Find and replace (Cmd+Option+F on a Mac)"),
        ("Primary+F3", "Find the word at the cursor"),
        ("Primary+G", "Go to line (or line:column)"),
        ("Primary+Shift+O", "Go to a class, method, property or field in the file"),
        ("Ctrl+Tab / Ctrl+Shift+Tab", "Next / previous tab of the Code window"),
        ("Primary+W / Primary+Shift+T", "Close the tab / open the last closed one again"),
        ("F8 / Shift+F8", "Next / previous error in the file"),
        ("Primary+Shift+F", "Find in Files, across the project"),
        ("Primary+/", "Comment or uncomment the lines"),
        ("Primary+D", "Select the next occurrence"),
        ("Alt+click / Primary+Alt+Down / Up", "Add a cursor"),
        ("Primary+Shift+D", "Duplicate the line or selected lines"),
        ("Primary+Shift+[ / ]", "Fold / unfold a brace block"),
        ("Tab", "Expand start, update or for on its own line"),
        ("F2 / F12", "Rename / go to definition"),
        ("Shift+Alt+Down / Up", "Duplicate the lines below / above"),
        ("Alt+Up / Down", "Move the lines up / down"),
        ("Primary+Shift+K", "Delete the lines"),
        ("Primary+Enter / Primary+Shift+Enter", "New line below / above"),
        ("Primary+C / Primary+X (nothing selected)", "Copy / cut the whole line; pasting it goes above the current line"),
        ("Primary+L", "Select the line (again: the next one too)"),
        ("Primary+] / Primary+[", "Indent / outdent the line"),
        ("Tab / Shift+Tab", "Indent / outdent"),
        ("Primary+Shift+\\", "Jump to the matching bracket"),
        ("Primary+= / Primary+- / Primary+0", "Bigger / smaller / normal text (or Ctrl+wheel)"),
        ("Ctrl+Space", "Suggestions"),
        ("Alt / Ctrl+arrows", "Move by word (Option on a Mac)"),
    ];

    protected override void OnGui(Gui gui)
    {
        gui.NextItemWidth(-1);
        gui.SearchField("##filter", ref _filter, "Search by name or key", 64);
        var words = _filter.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        bool Shown(string a, string b) => words.All(w => a.Contains(w, StringComparison.OrdinalIgnoreCase) || b.Contains(w, StringComparison.OrdinalIgnoreCase));

        using var scroll = gui.ScrollArea("##list");
        var commands = Editor.Commands.All
            .Where(c => c.Shortcut is not null)
            .Select(c => (Keys: c.Shortcut!.Value.ToDisplayString(Mac), What: c.MenuPath?.Replace("/", " › ") ?? c.Label))
            .Where(c => Shown(c.Keys, c.What))
            .OrderBy(c => c.What, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (commands.Count > 0 && gui.Section($"Commands ({commands.Count})##commands"))
            Table(gui, "##commandKeys", commands);

        var code = CodeEditorKeys.Select(k => (Keys: k.Keys.Replace("Primary", Mac ? "Cmd" : "Ctrl"), k.What)).Where(k => Shown(k.Keys, k.What)).ToList();
        if (code.Count > 0 && gui.Section($"Code editor ({code.Count})##code"))
            Table(gui, "##codeKeys", code);

        if (commands.Count == 0 && code.Count == 0) gui.Text("No shortcut matches.", TextTone.Muted);
    }

    static void Table(Gui gui, string id, List<(string Keys, string What)> rows)
    {
        using var table = gui.Table(id, [0.38f, 0.62f], resizable: true);
        foreach (var (keys, what) in rows)
        {
            gui.NextCell();
            gui.Text(keys, TextTone.Accent);
            gui.NextCell();
            gui.Text(what);
        }
    }
}
