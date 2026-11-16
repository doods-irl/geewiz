using Geewiz.Core;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host.Scripting;
using Geewiz.Projects;

namespace Geewiz.Editor.Host;

/// <summary>Assets > Export Package... and Import Package...: moving bundles of files between projects as .gwpkg.</summary>
public static class PackagePanels
{
    public const string ExportId = "geewiz.exportPackage";
    public const string ImportId = "geewiz.importPackage";

    public static void Register(EditorContext editor, Action<Action> defer)
    {
        editor.Panels.Register(new PanelDescriptor
        {
            Id = ExportId, Title = "Export Package", Create = () => new ExportPackagePanel(),
            DefaultZone = DockZone.Floating, MenuPath = "Assets/Export Package...", MenuOrder = 0, DefaultSize = new(520, 520),
        });
        editor.Panels.Register(new PanelDescriptor
        {
            Id = ImportId, Title = "Import Package", Create = () => new ImportPackagePanel(),
            DefaultZone = DockZone.Floating, MenuPath = "Assets/Import Package...", MenuOrder = 1, DefaultSize = new(560, 520),
        });
    }

    /// <summary>Opens Import Package with a .gwpkg already loaded (e.g. one dropped on the window).</summary>
    public static Action<string> OpenImport(EditorContext editor) => path =>
    {
        if (editor.Panels.Open(ImportId) is ImportPackagePanel panel) panel.Load(path);
    };
}

/// <summary>Pick files and folders from the project and write them to a .gwpkg.</summary>
sealed class ExportPackagePanel : EditorPanel
{
    static readonly TimeSpan RefreshEvery = TimeSpan.FromSeconds(2);

    [Persist] string _name = "";
    readonly PathField _output = new("exportOutput");
    readonly HashSet<string> _checked = new(StringComparer.Ordinal);
    List<string> _files = [];
    string? _listedRoot;
    DateTime _listedAt;
    string? _lastExport;
    string? _error;

    protected internal override void OnOpen()
    {
        // Start from whatever is selected in the Project panel.
        if (Editor.Project.Root is { } root && Editor.Selection.Active is ProjectItem item)
        {
            Refresh(root);
            var relative = Path.GetRelativePath(root, item.Path).Replace('\\', '/');
            _checked.UnionWith(Package.ResolveSelection(root, [relative == "." ? "" : relative]));
            if (_name.Length == 0) _name = relative == "." ? Editor.Project.Name ?? "Package" : Path.GetFileNameWithoutExtension(item.Path);
        }
    }

    protected internal override void OnGui(Gui gui)
    {
        if (Editor.Project.Root is not { } root)
        {
            gui.Text("Open a project first.", TextTone.Muted);
            return;
        }
        if (_listedRoot != root || DateTime.UtcNow - _listedAt > RefreshEvery) Refresh(root);
        if (_name.Length == 0) _name = Editor.Project.Name ?? "Package";
        if (_output.Value.Length == 0 || !_output.Value.EndsWith(Package.Extension, StringComparison.OrdinalIgnoreCase))
            _output.Value = Path.Combine(Path.GetDirectoryName(Editor.Project.Location!)!, _name + Package.Extension);

        gui.Text("Package name");
        gui.NextItemWidth(-1);
        gui.TextField("##name", ref _name, 64);
        gui.Text("Save to");
        _output.Draw(gui, ("Choose...", () => NativeDialogs.ChooseSaveLocation("Save the package as", Path.GetFileName(_output.Value))));

        var chosen = _files.Where(_checked.Contains).ToList();
        var bytes = chosen.Sum(f => new FileInfo(Path.Combine(root, f)).Length);
        gui.Text($"{chosen.Count} file{(chosen.Count == 1 ? "" : "s")}, {ProjectItem.FormatSize(bytes)}", TextTone.Muted);
        if (chosen.Any(f => new ImportItem(new PackageFile(f, 0, ""), ImportStatus.New).IsEditorScript))
            gui.Paragraph("Includes scripts: they run code in the project of whoever imports this package.", TextTone.Warning);

        using (gui.Disabled(chosen.Count == 0 || _name.Trim().Length == 0))
        {
            if (gui.Button("Export")) Export(root, chosen);
        }
        if (_lastExport is not null)
        {
            gui.SameLine();
            if (gui.Button("Show in Finder")) Editor.Project.Reveal(_lastExport);
        }
        gui.SameLine();
        if (gui.Button("All")) _checked.UnionWith(_files);
        gui.SameLine();
        if (gui.Button("None")) _checked.Clear();
        if (_error is not null) gui.Paragraph(_error, TextTone.Error);

        gui.Separator();
        using var scroll = gui.ScrollArea("##files");
        DrawFolder(gui, "", 0);
    }

    // Folders get a checkbox that checks/unchecks everything under them.
    void DrawFolder(Gui gui, string prefix, int depth)
    {
        var inHere = _files.Where(f => f.StartsWith(prefix, StringComparison.Ordinal)).ToList();
        var subfolders = inHere.Select(f => f[prefix.Length..]).Where(r => r.Contains('/'))
            .Select(r => r[..r.IndexOf('/')]).Distinct().Order(StringComparer.OrdinalIgnoreCase);

        foreach (var sub in subfolders)
        {
            var folder = prefix + sub + "/";
            var under = inHere.Where(f => f.StartsWith(folder, StringComparison.Ordinal)).ToList();
            var all = under.All(_checked.Contains);
            using (gui.Id(folder))
            {
                Indent(gui, depth);
                if (gui.Toggle($"{sub}/", ref all))
                {
                    if (all) _checked.UnionWith(under);
                    else _checked.ExceptWith(under);
                }
            }
            DrawFolder(gui, folder, depth + 1);
        }

        foreach (var file in inHere.Where(f => !f[prefix.Length..].Contains('/')))
        {
            var on = _checked.Contains(file);
            using (gui.Id(file))
            {
                Indent(gui, depth);
                if (gui.Toggle(Path.GetFileName(file), ref on))
                {
                    if (on) _checked.Add(file);
                    else _checked.Remove(file);
                }
            }
        }
    }

    static void Indent(Gui gui, int depth)
    {
        if (depth == 0) return;
        gui.Text(new string(' ', depth * 4));
        gui.SameLine();
    }

    void Refresh(string root)
    {
        _files = Package.ResolveSelection(root, [""]);
        _checked.IntersectWith(_files);
        _listedRoot = root;
        _listedAt = DateTime.UtcNow;
    }

    void Export(string root, List<string> files)
    {
        try
        {
            var output = Path.GetFullPath(_output.Value.Trim());
            Package.Export(root, files, output, _name.Trim());
            _lastExport = output;
            _error = null;
            Log.Info($"Exported {files.Count} file{(files.Count == 1 ? "" : "s")} to {output}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _error = e.Message;
        }
    }
}

/// <summary>Preview a .gwpkg against the project, choose files, import them.</summary>
sealed class ImportPackagePanel : EditorPanel
{
    readonly PathField _path = new("importPath");
    readonly HashSet<string> _chosen = new(StringComparer.Ordinal);
    PackageManifest? _manifest;
    List<ImportItem> _plan = [];
    string? _loaded;
    string? _error;

    public void Load(string path)
    {
        _path.Value = path;
        _loaded = null;
    }

    protected internal override void OnGui(Gui gui)
    {
        if (Editor.Project.Root is not { } root)
        {
            gui.Text("Open a project first.", TextTone.Muted);
            return;
        }

        gui.Text($"A {Package.Extension} file (or drop one on the window):");
        _path.Draw(gui, ("Choose...", () => NativeDialogs.ChooseFile("Choose a package to import")));
        var path = _path.Value.Trim();
        if (path.Length > 0 && path != _loaded) Plan(path, root);
        if (_error is not null) gui.Paragraph(_error, TextTone.Error);
        if (_manifest is null) return;

        gui.Heading(_manifest.Name);
        if (_manifest.SourceProject is { } source) gui.Text($"Exported from \"{source}\"", TextTone.Muted);
        int added = _plan.Count(i => i.Status == ImportStatus.New), changed = _plan.Count(i => i.Status == ImportStatus.Changed);
        gui.Text($"{added} new, {changed} changed, {_plan.Count - added - changed} already in the project", TextTone.Muted);
        if (_plan.Any(i => i.IsEditorScript && _chosen.Contains(i.File.Path)))
            gui.Paragraph("This imports scripts, which run code: editor scripts straight away, game scripts in Play mode. Only import packages you trust.", TextTone.Warning);

        var count = _plan.Count(i => _chosen.Contains(i.File.Path));
        using (gui.Disabled(count == 0))
        {
            if (gui.Button($"Import {count} file{(count == 1 ? "" : "s")}")) Import(path, root);
        }
        gui.SameLine();
        if (gui.Button("All")) _chosen.UnionWith(_plan.Where(i => i.Status != ImportStatus.Identical).Select(i => i.File.Path));
        gui.SameLine();
        if (gui.Button("None")) _chosen.Clear();

        gui.Separator();
        using var scroll = gui.ScrollArea("##plan");
        foreach (var item in _plan)
        {
            using var id = gui.Id(item.File.Path);
            var on = _chosen.Contains(item.File.Path);
            using (gui.Disabled(item.Status == ImportStatus.Identical))
            {
                if (gui.Toggle(item.File.Path, ref on))
                {
                    if (on) _chosen.Add(item.File.Path);
                    else _chosen.Remove(item.File.Path);
                }
            }
            gui.SameLine();
            switch (item.Status)
            {
                case ImportStatus.New: gui.Text("new", TextTone.Success); break;
                case ImportStatus.Changed: gui.Text("replaces the project's version", TextTone.Warning); break;
                default: gui.Text("already in the project", TextTone.Muted); break;
            }
            if (item.IsEditorScript)
            {
                gui.SameLine();
                gui.Text("· script", TextTone.Warning);
            }
        }
    }

    void Plan(string path, string root)
    {
        _loaded = path;
        _manifest = null;
        _plan = [];
        _chosen.Clear();
        try
        {
            if (!File.Exists(path)) throw new FileNotFoundException($"{path} doesn't exist.");
            _manifest = Package.ReadManifest(path);
            _plan = Package.PlanImport(path, root);
            // New and changed files start checked; identical ones have nothing to do.
            _chosen.UnionWith(_plan.Where(i => i.Status != ImportStatus.Identical).Select(i => i.File.Path));
            _error = null;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            _error = e.Message;
        }
    }

    void Import(string path, string root)
    {
        try
        {
            var written = Package.Import(path, root, _chosen);
            Log.Info($"Imported {written} file{(written == 1 ? "" : "s")} from {Path.GetFileName(path)}.");
            Plan(path, root); // refresh statuses: everything just imported is now identical
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            _error = e.Message;
        }
    }
}
