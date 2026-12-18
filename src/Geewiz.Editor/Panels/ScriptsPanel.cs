using System.Numerics;
using Geewiz.Editor.Host.Scripting;
using Geewiz.Projects;
using Geewiz.Scripting;
using ImGuiNET;

namespace Geewiz.Editor.Host.Panels;

/// <summary>
/// The project's editor scripts: which folder is open, compile status per unit, errors (click to open
/// the file at the line), and buttons to create new scripts from templates.
/// </summary>
sealed class ScriptsPanel(ScriptHost scripts, Action<string> runCommand) : EditorPanel
{
    static readonly string[] TemplateNames = ["Game script", "Editor panel", "Editor menu command"];

    [Persist] string _newName = "";
    [Persist] int _newTemplate;
    string? _createError;
    string _filter = "";
    bool _errorsOnly;

    bool Matches(ScriptDiagnostic diagnostic) =>
        (!_errorsOnly || diagnostic.Severity == ScriptSeverity.Error) &&
        (_filter.Length == 0 || diagnostic.ToString().Contains(_filter, StringComparison.OrdinalIgnoreCase) ||
         diagnostic.File?.Contains(_filter, StringComparison.OrdinalIgnoreCase) == true);

    public static PanelDescriptor CreateDescriptor(ScriptHost scripts, Action<string> runCommand) => new()
    {
        Id = "geewiz.scripts", Title = "Scripts", Create = () => new ScriptsPanel(scripts, runCommand),
        DefaultZone = DockZone.Bottom, MenuOrder = 103, DefaultSize = new(620, 360),
    };

    protected internal override void OnGui(Gui gui)
    {
        if (scripts.ProjectRoot is not { } root)
        {
            DrawOpenProject(gui);
            return;
        }

        DrawProjectHeader(gui, root);
        gui.Separator();
        DrawNewScript(gui);
        gui.Separator();

        if (scripts.Units.Any(unit => unit.Diagnostics.Count > 0))
        {
            if (scripts.Units.SelectMany(u => u.Diagnostics).FirstOrDefault(d => d.Severity == ScriptSeverity.Error && d.File != null && Matches(d)) is { } first)
            {
                if (gui.Button($"Open first error · {Path.GetFileName(first.File)} ({first.Line}, {first.Column})"))
                    OpenInEditor(first.File!, first.Line, first.Column);
                gui.Tooltip(first.Message);
            }
            gui.SearchField("##diagnostics", ref _filter, "Filter by file, error code or message");
            gui.Toggle("Errors only", ref _errorsOnly);
            gui.SameLine();
            if (gui.Button("Copy diagnostics"))
                gui.SetClipboard(string.Join(Environment.NewLine, scripts.Units.SelectMany(u => u.Diagnostics)
                    .Where(Matches).Select(d => d.File == null ? d.ToString() : $"{d.File}({d.Line},{d.Column}) {d.Id} {d.Message}")));
        }

        using var scroll = gui.ScrollArea("##units");
        foreach (var unit in scripts.Units.OrderByDescending(u => u.Diagnostics.Any(d => d.Severity == ScriptSeverity.Error)))
        {
            using var id = gui.Id(unit.Folder);
            DrawUnit(gui, unit);
        }
    }

    void DrawOpenProject(Gui gui)
    {
        gui.Paragraph("No project is open. C# files in a project's Assets/ folder compile as you save them.", TextTone.Muted);
        if (gui.Button("New Project...")) runCommand("file.newProject");
        gui.SameLine();
        if (gui.Button("Open Project...")) runCommand("file.openProject");
    }

    void DrawProjectHeader(Gui gui, string root)
    {
        gui.Text($"Project: {Editor.Project.Location ?? root}");
        gui.Text("Game scripts anywhere in Assets/ compile when you save; add them to objects from the Inspector.", TextTone.Muted);
        gui.Text("Editor scripts in Assets/Editor/ extend the editor. Each subfolder there is its own assembly.", TextTone.Muted);
        if (gui.Button("Show scripts folder")) CodeEditorLauncher.Reveal(scripts.EditorFolder!);
        gui.SameLine();
        if (gui.Button("Recompile All")) scripts.RecompileAll();

    }

    void DrawNewScript(Gui gui)
    {
        gui.NextItemWidth(160);
        gui.Dropdown("##template", ref _newTemplate, TemplateNames);
        gui.SameLine();
        gui.NextItemWidth(220);
        gui.TextField("##name", ref _newName, 64);
        gui.SameLine();
        var valid = ScriptTemplates.ValidateClassName(_newName, out var nameError);
        using (gui.Disabled(valid is null))
        {
            if (gui.Button("New Script")) Create(valid!);
        }

        if (_newName.Length > 0 && nameError is not null) gui.Text(nameError, TextTone.Warning);
        else if (_createError is not null) gui.Text(_createError, TextTone.Error);
    }

    void Create(string className)
    {
        var template = (ScriptTemplate)_newTemplate;
        var folder = ScriptTemplates.IsGame(template)
            ? ProjectFolders.Full(scripts.ProjectRoot!, ProjectFolders.Scripts)
            : scripts.EditorFolder!;
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, className + ".cs");
        if (File.Exists(path))
        {
            _createError = $"{className}.cs already exists.";
            return;
        }

        File.WriteAllText(path, ScriptTemplates.Render(template, className));
        _createError = null;
        _newName = "";
        OpenInEditor(path, 1, 1);
    }

    void DrawUnit(Gui gui, ScriptUnit unit)
    {
        var errors = unit.Diagnostics.Count(d => d.Severity == ScriptSeverity.Error);
        var (status, tone) = unit.State switch
        {
            ScriptUnitState.Pending or ScriptUnitState.Compiling => ("compiling...", TextTone.Warning),
            ScriptUnitState.Failed => ($"{errors} error{(errors == 1 ? "" : "s")}", TextTone.Error),
            _ when unit.Files.Count == 0 => ("no scripts", TextTone.Muted),
            _ => ("compiled", TextTone.Success),
        };

        if (!gui.Section($"{unit.Name}###unit", defaultOpen: true)) return;
        using var indent = gui.Indent();

        gui.Text(status, tone);
        if (unit.Files.Count > 0)
        {
            gui.SameLine();
            var timing = unit.LastCompiled is { } at ? $"  ·  {unit.Files.Count} file{(unit.Files.Count == 1 ? "" : "s")}  ·  {unit.LastCompileDuration.TotalMilliseconds:F0} ms at {at:HH:mm:ss}" : "";
            gui.Text(timing, TextTone.Muted);
        }
        if (unit.State == ScriptUnitState.Failed && unit.Extension is { State: Extensions.ExtensionState.Loaded })
            gui.Text("The last good build is still running.", TextTone.Muted);

        for (var i = 0; i < unit.Diagnostics.Count; i++)
        {
            var diagnostic = unit.Diagnostics[i];
            if (!Matches(diagnostic)) continue;
            var color = diagnostic.Severity == ScriptSeverity.Error ? new Vector4(1f, 0.45f, 0.4f, 1f) : new Vector4(0.95f, 0.75f, 0.3f, 1f);
            ImGui.PushStyleColor(ImGuiCol.Text, color);
            var clicked = gui.Selectable($"{diagnostic}##d{i}", false);
            ImGui.PopStyleColor();
            if (diagnostic.File is not null)
            {
                gui.Tooltip($"{diagnostic.File} ({diagnostic.Line}, {diagnostic.Column})\n{diagnostic.Message}");
                if (clicked) OpenInEditor(diagnostic.File, diagnostic.Line, diagnostic.Column);
            }
        }

        // Registration problems found after loading (e.g. a [MenuItem] with the wrong signature).
        foreach (var error in unit.Extension?.Errors ?? []) gui.Paragraph(error, TextTone.Warning);
        gui.Space();
    }

    void OpenInEditor(string file, int line, int column) => Editor.Project.OpenInCodeEditor(file, line, column);
}
