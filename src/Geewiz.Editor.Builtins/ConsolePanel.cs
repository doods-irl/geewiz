using System.Text.RegularExpressions;
using Geewiz.Core;

namespace Geewiz.Editor.Builtins;

/// <param name="Line">1-based.</param>
public sealed record FileLink(string File, int Line, int Column);

public static partial class ConsoleLinks
{
    // Compiler diagnostics: /path/File.cs(12,5)   Stack traces: in /path/File.cs:line 12
    [GeneratedRegex(@"(?<file>(?:[A-Za-z]:)?[\\/][^\r\n:""]+?\.cs)\((?<line>\d+),(?<col>\d+)\)")]
    private static partial Regex DiagnosticPattern();

    [GeneratedRegex(@" in (?<file>(?:[A-Za-z]:)?[\\/][^\r\n:""]+?\.cs):line (?<line>\d+)")]
    private static partial Regex StackFramePattern();

    /// <summary>Source locations mentioned in a log message, in order, without duplicates.</summary>
    public static List<FileLink> Parse(string text)
    {
        var links = new List<FileLink>();
        foreach (Match m in DiagnosticPattern().Matches(text))
            if (int.TryParse(m.Groups["line"].Value, out var line) && int.TryParse(m.Groups["col"].Value, out var column))
                Add(new FileLink(m.Groups["file"].Value, line, column));
        foreach (Match m in StackFramePattern().Matches(text))
            if (int.TryParse(m.Groups["line"].Value, out var frameLine)) Add(new FileLink(m.Groups["file"].Value, frameLine, 1));
        return links;

        void Add(FileLink link)
        {
            if (!links.Contains(link)) links.Add(link);
        }
    }
}

/// <summary>Log entries as text to paste into a bug report or chat: everything needed to find the problem.</summary>
public static class ConsoleReport
{
    /// <summary>One entry in full: level, time, where it came from (editor, system, project) and the whole message.</summary>
    public static string Format(LogEntry entry, string? project)
    {
        var text = new System.Text.StringBuilder();
        text.AppendLine($"{entry.Level} at {entry.Time:yyyy-MM-dd HH:mm:ss.fff}");
        text.AppendLine($"Geewiz editor · {System.Runtime.InteropServices.RuntimeInformation.OSDescription} · {System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}");
        if (!string.IsNullOrEmpty(project)) text.AppendLine($"Project: {project}");
        text.AppendLine();
        text.Append(entry.Message.TrimEnd());
        return text.ToString();
    }

    /// <summary>Several entries, oldest first, one after another.</summary>
    public static string Format(IEnumerable<LogEntry> entries, string? project) =>
        string.Join("\n\n----------------------------------------\n\n", entries.Select(e => Format(e, project)));
}

/// <summary>The editor log, filterable by level and text. Select a message to see all of it and open the files it mentions.</summary>
[Panel("Console", Id = "geewiz.console", Zone = DockZone.Bottom, OpenByDefault = true, MenuOrder = 12)]
public sealed class ConsolePanel : EditorPanel
{
    const int MaxLinks = 6;

    [Persist] bool _showInfo = true;
    [Persist] bool _showWarnings = true;
    [Persist] bool _showErrors = true;
    [Persist] string _filter = "";
    [Persist] bool _collapse;

    readonly List<LogEntry> _entries = [];
    long _version = -1;
    long _selectedId = -1;

    protected override void OnGui(Gui gui)
    {
        if (Log.Version != _version)
        {
            Log.CopyTo(_entries);
            _version = Log.Version;
        }

        var (info, warnings, errors) = Count();

        if (gui.Button("Clear")) Log.Clear();
        gui.SameLine();
        if (gui.Button("Copy All")) gui.SetClipboard(ConsoleReport.Format(_entries.Where(IsShown), Editor.Project.Name));
        gui.Tooltip("Copies every message shown here, with full details, ready to paste");
        gui.SameLine();
        gui.Toggle($"Info {info}##info", ref _showInfo);
        gui.SameLine();
        gui.Toggle($"Warnings {warnings}##warnings", ref _showWarnings);
        gui.SameLine();
        gui.Toggle($"Errors {errors}##errors", ref _showErrors);
        gui.SameLine();
        gui.Toggle("Collapse", ref _collapse);
        gui.Tooltip("Show a message repeated word for word once, at its latest, with how many times it came");
        gui.SameLine();
        gui.NextItemWidth(-60);
        gui.TextField("Filter", ref _filter, 128);

        var shown = Shown();
        LogEntry? selected = null;
        if (_selectedId >= 0)
            foreach (var entry in _entries)
                if (entry.Id == _selectedId) selected = entry;

        var detailsHeight = selected is null ? 0 : MathF.Min(180, gui.AvailableSize.Y * 0.45f);
        using (gui.ScrollArea("##log", selected is null ? 0 : gui.AvailableSize.Y - detailsHeight, stickToBottom: true))
        {
            // Only the rows on screen are drawn; the rest are gaps of the same height (the log holds up to 5,000 lines).
            var gap = 0f;
            var drew = false;
            for (var i = 0; i < shown.Count; i++)
            {
                var entry = shown[i];
                if (_rowHeight > 0 && !gui.IsVisible(gap, _rowHeight))
                {
                    if (drew) { gap += (shown.Count - i) * _rowHeight; break; } // past the bottom: the rest at once
                    gap += _rowHeight;
                    continue;
                }
                if (gap > 0) { gui.Gap(gap); gap = 0; }
                drew = true;
                var top = gui.CursorY;
                var tone = entry.Level switch { LogLevel.Error => TextTone.Error, LogLevel.Warning => TextTone.Warning, _ => TextTone.Normal };
                var repeats = _collapse && _repeats.TryGetValue(entry.Id, out var n) && n > 1 ? $"   ×{n}" : "";
                if (gui.Selectable($"{entry.Time:HH:mm:ss}  {FirstLine(entry.Message)}{repeats}##{entry.Id}", entry.Id == _selectedId, tone))
                    _selectedId = entry.Id == _selectedId ? -1 : entry.Id;
                if (gui.ContextMenu($"##row{entry.Id}"))
                {
                    if (gui.MenuItem("Copy with Details")) gui.SetClipboard(ConsoleReport.Format(entry, Editor.Project.Name));
                    if (gui.MenuItem("Copy Message")) gui.SetClipboard(entry.Message);
                    gui.EndContextMenu();
                }
                if (gui.CursorY - top is > 0 and var height) _rowHeight = height;
            }
            if (gap > 0) gui.Gap(gap);
        }

        if (selected is { } details) DrawDetails(gui, details);
    }

    float _rowHeight;
    readonly List<LogEntry> _shown = [];
    (long Version, string Filter, bool Info, bool Warnings, bool Errors, bool Collapse) _shownKey = (-1, "", false, false, false, false);
    readonly Dictionary<long, int> _repeats = [];
    (long Version, int Info, int Warnings, int Errors) _counts = (-1, 0, 0, 0);

    /// <summary>The entries that pass the level toggles and the filter, worked out again only when one of those or the log changes.</summary>
    List<LogEntry> Shown()
    {
        var key = (_version, _filter, _showInfo, _showWarnings, _showErrors, _collapse);
        if (_shownKey == key) return _shown;
        _shownKey = key;
        _shown.Clear();
        _repeats.Clear();
        if (!_collapse)
        {
            foreach (var entry in _entries)
                if (IsShown(entry)) _shown.Add(entry);
            return _shown;
        }
        // Collapsed: each distinct message once, where it last came, with how many times.
        var latest = new Dictionary<(LogLevel, string), (LogEntry Entry, int Count)>();
        foreach (var entry in _entries)
        {
            if (!IsShown(entry)) continue;
            var count = latest.TryGetValue((entry.Level, entry.Message), out var seen) ? seen.Count + 1 : 1;
            latest[(entry.Level, entry.Message)] = (entry, count);
        }
        foreach (var (entry, count) in latest.Values.OrderBy(v => v.Entry.Id))
        {
            _shown.Add(entry);
            _repeats[entry.Id] = count;
        }
        return _shown;
    }

    (int Info, int Warnings, int Errors) Count()
    {
        if (_counts.Version != _version)
        {
            int info = 0, warnings = 0, errors = 0;
            foreach (var entry in _entries)
            {
                if (entry.Level == LogLevel.Info) info++;
                else if (entry.Level == LogLevel.Warning) warnings++;
                else errors++;
            }
            _counts = (_version, info, warnings, errors);
        }
        return (_counts.Info, _counts.Warnings, _counts.Errors);
    }

    bool IsShown(LogEntry entry)
    {
        var levelShown = entry.Level switch
        {
            LogLevel.Info => _showInfo,
            LogLevel.Warning => _showWarnings,
            _ => _showErrors,
        };
        return levelShown && (_filter.Length == 0 || entry.Message.Contains(_filter, StringComparison.OrdinalIgnoreCase));
    }

    void DrawDetails(Gui gui, LogEntry entry)
    {
        gui.Separator();
        foreach (var link in ConsoleLinks.Parse(entry.Message).Take(MaxLinks))
        {
            if (gui.Button($"Open {Path.GetFileName(link.File)}:{link.Line}##{link.File}:{link.Line}"))
                Editor.Project.OpenInCodeEditor(link.File, link.Line, link.Column);
            gui.Tooltip(link.File);
            gui.SameLine();
        }
        gui.Text($"{entry.Level} at {entry.Time:HH:mm:ss.fff}", TextTone.Muted);
        gui.SameLine();
        if (gui.Button("Copy##details")) gui.SetClipboard(ConsoleReport.Format(entry, Editor.Project.Name));
        gui.Tooltip("Copies the whole message with the time, editor version, system and project: paste it into a bug report");

        // Select any part with the mouse and copy it with Cmd/Ctrl+C.
        gui.SelectableText($"details{entry.Id}", entry.Message);
    }

    static string FirstLine(string message)
    {
        var newline = message.IndexOf('\n');
        return newline < 0 ? message : message[..newline] + "  …";
    }
}
