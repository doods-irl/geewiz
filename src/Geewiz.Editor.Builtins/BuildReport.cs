using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Geewiz.Core;

namespace Geewiz.Editor.Builtins;

/// <summary>What a built game is made of: every file with its size, kept so that builds can be compared (<c>Library/BuildReports</c>).</summary>
public sealed class BuildReport
{
    public const string Folder = "Library/BuildReports";
    const int Kept = 20;

    /// <summary>One file. <paramref name="Path"/> is as in the project for the game's own ("Assets/…"), or under <c>Engine/</c> or <c>Runtime/</c>.</summary>
    public sealed record Entry(string Path, long Size);

    public DateTime Made { get; set; }
    public string Name { get; set; } = "";
    public double Seconds { get; set; }
    public List<Entry> Files { get; set; } = [];

    public long Total => Files.Sum(f => f.Size);

    static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    // ---------------------------------------------------------------- making and keeping them

    /// <summary>Lists what is in a built game's folder.</summary>
    public static BuildReport Of(string buildFolder, string name, double seconds = 0)
    {
        var report = new BuildReport { Made = DateTime.Now, Name = name, Seconds = seconds };
        foreach (var file in new DirectoryInfo(buildFolder).EnumerateFiles("*", SearchOption.AllDirectories))
        {
            if (file.LinkTarget is not null) continue;      // another name for a file that is counted already
            var path = Path.GetRelativePath(buildFolder, file.FullName).Replace('\\', '/');
            report.Files.Add(new(path.StartsWith("Game/", StringComparison.Ordinal) ? path["Game/".Length..] : path, file.Length));
        }
        report.Files.Sort((a, b) => b.Size.CompareTo(a.Size));
        return report;
    }

    public void Save(string projectRoot)
    {
        var folder = Directory.CreateDirectory(Path.Combine(projectRoot, Folder)).FullName;
        File.WriteAllText(Path.Combine(folder, $"{Made:yyyyMMdd-HHmmss-fff}.json"), JsonSerializer.Serialize(this, Json));
        foreach (var old in Saved(projectRoot).Skip(Kept)) File.Delete(old);
    }

    /// <summary>The files of the reports kept, newest first.</summary>
    public static IReadOnlyList<string> Saved(string projectRoot) =>
        Directory.Exists(Path.Combine(projectRoot, Folder)) ? [.. Directory.EnumerateFiles(Path.Combine(projectRoot, Folder), "*.json").OrderDescending(StringComparer.Ordinal)] : [];

    public static BuildReport? Load(string file)
    {
        try { return JsonSerializer.Deserialize<BuildReport>(File.ReadAllText(file), Json); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { Log.Warning($"Couldn't read {Path.GetFileName(file)}: {e.Message}"); return null; }
    }

    // ---------------------------------------------------------------- what it says

    /// <summary>What sort of thing a file is, in the words the report uses.</summary>
    public static string KindOf(string path)
    {
        if (path.StartsWith("Runtime/", StringComparison.Ordinal)) return ".NET runtime";
        if (path.StartsWith("Engine/Shaders/", StringComparison.Ordinal)) return "Compiled shaders";
        if (path.StartsWith("Engine/", StringComparison.Ordinal)) return "Engine";
        if (path.StartsWith("Library/", StringComparison.Ordinal)) return "Prepared assets";
        if (path.StartsWith("ProjectSettings/", StringComparison.Ordinal)) return "Settings";
        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".png" or ".jpg" or ".jpeg" or ".tga" or ".bmp" or ".gif" or ".hdr" or ".exr" or ".dds" => "Textures",
            ".fbx" or ".obj" or ".gltf" or ".glb" or ".bin" or ".mtl" => "Models",
            ".wav" or ".ogg" or ".mp3" or ".flac" => "Sounds",
            ".scene" => "Scenes",
            ".prefab" => "Prefabs",
            ".cs" or ".graph" => "Scripts",
            ".shader" or ".shadergraph" or ".glsl" => "Shaders",
            ".ttf" or ".otf" or ".ttc" => "Fonts",
            _ => "Other",
        };
    }

    public static bool IsGame(string path) => path.StartsWith("Assets/", StringComparison.Ordinal) || path.StartsWith("Library/", StringComparison.Ordinal) || path.StartsWith("ProjectSettings/", StringComparison.Ordinal);

    /// <summary>The size of each kind of thing, largest first.</summary>
    public IReadOnlyList<(string Kind, long Size, int Count)> ByKind() =>
        [.. Files.GroupBy(f => KindOf(f.Path)).Select(g => (g.Key, g.Sum(f => f.Size), g.Count())).OrderByDescending(k => k.Item2)];

    /// <summary>What is bigger or smaller than in another build, the largest change first. New files count from 0, and ones that are gone go to 0.</summary>
    public IReadOnlyList<(string Path, long Before, long Now)> Since(BuildReport before)
    {
        var then = before.Files.GroupBy(f => f.Path).ToDictionary(g => g.Key, g => g.First().Size, StringComparer.Ordinal);
        var now = Files.GroupBy(f => f.Path).ToDictionary(g => g.Key, g => g.First().Size, StringComparer.Ordinal);
        return [.. then.Keys.Union(now.Keys).Select(p => (Path: p, Before: then.GetValueOrDefault(p), Now: now.GetValueOrDefault(p)))
            .Where(c => c.Before != c.Now).OrderByDescending(c => Math.Abs(c.Now - c.Before)).ThenBy(c => c.Path, StringComparer.Ordinal)];
    }

    /// <summary>Assets that are the same file more than once, the most wasteful first. Reads only files of equal size.</summary>
    public static IReadOnlyList<(long Size, IReadOnlyList<string> Paths)> Duplicates(string projectRoot, IEnumerable<Entry> files)
    {
        var found = new List<(long Size, IReadOnlyList<string> Paths)>();
        foreach (var same in files.Where(f => f.Size >= 1024 && f.Path.StartsWith("Assets/", StringComparison.Ordinal) && !AssetDatabase.IsMeta(f.Path)).GroupBy(f => f.Size).Where(g => g.Count() > 1))
        {
            var byContent = same.Select(f => (f.Path, Hash: HashOf(Path.Combine(projectRoot, f.Path)))).Where(f => f.Hash is not null).GroupBy(f => f.Hash);
            foreach (var group in byContent.Where(g => g.Count() > 1)) found.Add((same.Key, [.. group.Select(f => f.Path).Order(StringComparer.Ordinal)]));
        }
        return [.. found.OrderByDescending(d => d.Size * (d.Paths.Count - 1))];
    }

    static string? HashOf(string file)
    {
        try { using var stream = File.OpenRead(file); return Convert.ToHexString(SHA256.HashData(stream)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public static string Size(long bytes)
    {
        var size = Math.Abs(bytes);
        var text = size < 1000 ? $"{size} B" : size < 999_500 ? $"{size / 1000.0:0} KB" : size < 99_950_000 ? $"{size / 1e6:0.0} MB" : size < 999_500_000 ? $"{size / 1e6:0} MB" : $"{size / 1e9:0.00} GB";
        return bytes < 0 ? "-" + text : text;
    }

    /// <summary>The report as text, to paste somewhere.</summary>
    public string ToText()
    {
        var lines = new List<string> { $"{Name}, built {Made:yyyy-MM-dd HH:mm}: {Size(Total)} in {Files.Count} files", "" };
        lines.AddRange(ByKind().Select(k => $"{Size(k.Size),10}  {k.Kind} ({k.Count})"));
        lines.Add("");
        lines.AddRange(Files.Where(f => IsGame(f.Path)).Take(50).Select(f => $"{Size(f.Size),10}  {f.Path}"));
        return string.Join('\n', lines) + "\n";
    }
}

/// <summary>Project files that stay out of built games, though they stay in the project (<c>leaveOut</c> in ProjectSettings/Build.json).</summary>
public static class LeftOut
{
    public static IReadOnlyList<string> Load(string root)
    {
        try { return Read(root)["leaveOut"] is JsonArray list ? [.. list.Select(n => (string?)n).OfType<string>()] : []; }
        catch (Exception e) when (e is IOException or JsonException or InvalidOperationException) { Log.Warning($"Couldn't read {FlowFiles.BuildFile}: {e.Message}"); return []; }
    }

    static JsonObject Read(string root)
    {
        var path = Path.Combine(root, FlowFiles.BuildFile);
        return File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? [] : [];
    }

    /// <summary>Leaves a file (or a folder and all in it) out of builds, or puts it back in.</summary>
    public static void Set(IEditorContext editor, string root, IReadOnlyCollection<string> paths, bool leaveOut)
    {
        var before = Load(root);
        var after = leaveOut ? before.Union(paths, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList() : before.Except(paths, StringComparer.Ordinal).ToList();
        if (after.SequenceEqual(before)) return;
        editor.Undo.Execute(leaveOut ? "Leave Out of Builds" : "Put Back in Builds", () => Write(root, after), () => Write(root, before));
    }

    static void Write(string root, IReadOnlyList<string> paths)
    {
        try
        {
            var json = Read(root);
            if (paths.Count == 0) json.Remove("leaveOut"); else json["leaveOut"] = new JsonArray([.. paths.Select(p => (JsonNode)p)]);
            Directory.CreateDirectory(Path.Combine(root, "ProjectSettings"));
            File.WriteAllText(Path.Combine(root, FlowFiles.BuildFile), json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { Log.Error($"Couldn't save {FlowFiles.BuildFile}: {e.Message}"); }
    }

    /// <summary>Whether a project file is one of these, inside one of these, or the settings (.meta) beside one.</summary>
    public static bool Covers(IReadOnlyList<string> leftOut, string relative)
    {
        foreach (var path in leftOut)
            if (relative.StartsWith(path, StringComparison.Ordinal) && (relative.Length == path.Length || relative[path.Length] == '/' || relative.AsSpan(path.Length).SequenceEqual(AssetDatabase.MetaExtension))) return true;
        return false;
    }
}

/// <summary>Window > Build Report: how big the last builds were and why.</summary>
[Panel("Build Report", Id = "geewiz.buildReport", Zone = DockZone.Floating, Menu = "Window/Build Report", MenuOrder = 31, Width = 680, Height = 560)]
public sealed class BuildReportPanel : EditorPanel
{
    static readonly Tab[] Pages = [new("What's in It"), new("Largest Files"), new("Since the Last"), new("To Save Space")];
    [Persist] int _page;
    int _chosen;
    string _filter = "";
    string? _root;
    IReadOnlyList<string> _saved = [];
    BuildReport? _report, _before;
    long _lookedAt;
    IReadOnlyList<(string Kind, long Size, int Count)> _kinds = [];
    IReadOnlyList<(string Path, long Before, long Now)> _changes = [];
    (IReadOnlyList<BuildReport.Entry> Unused, IReadOnlyList<(long Size, IReadOnlyList<string> Paths)> Same)? _savings;

    protected override void OnGui(Gui gui)
    {
        if (Editor.Project.Root is not { } root) { gui.Text("Open a project to see its builds.", TextTone.Muted); return; }
        Look(root);
        if (_report is not { } report)
        {
            gui.Paragraph("Shows how big a built game is and what makes it so: each kind of thing, the largest files, what changed since the build before, and what could be left out. File > Build Game makes the first one.", TextTone.Muted);
            return;
        }
        var names = _saved.Select((f, i) => i == _chosen ? $"{report.Made:d MMM HH:mm}  ·  {BuildReport.Size(report.Total)}" : When(f)).ToList();
        gui.NextItemWidth(260);
        if (gui.Dropdown("##build", ref _chosen, names)) Show(root);
        gui.SameLine();
        if (gui.Button("Copy as Text")) gui.SetClipboard(report.ToText());
        var game = report.Files.Where(f => BuildReport.IsGame(f.Path)).Sum(f => f.Size);
        gui.Text($"{BuildReport.Size(report.Total)}: the game {BuildReport.Size(game)}, what runs it {BuildReport.Size(report.Total - game)}{(report.Seconds > 0 ? $". Built in {report.Seconds:0.0} s" : "")}{Change(report)}");

        gui.Tabs("##pages", Pages, ref _page, closable: false);
        using (gui.ScrollArea("##page"))
        {
            if (_page == 0) DrawKinds(gui, report);
            else if (_page == 1) DrawFiles(gui, root, report);
            else if (_page == 2) DrawChanges(gui);
            else DrawSavings(gui, root, report);
        }
    }

    string Change(BuildReport report) => _before is null || report.Total == _before.Total ? "" : $". {BuildReport.Size(Math.Abs(report.Total - _before.Total))} {(report.Total > _before.Total ? "more" : "less")} than the build before";

    static string When(string file) => DateTime.TryParseExact(Path.GetFileNameWithoutExtension(file), "yyyyMMdd-HHmmss-fff", null, System.Globalization.DateTimeStyles.None, out var at) ? $"{at:d MMM HH:mm}" : Path.GetFileName(file);

    void Look(string root)
    {
        if (root == _root && Environment.TickCount64 - _lookedAt < 1000) return;
        _lookedAt = Environment.TickCount64;
        var saved = BuildReport.Saved(root);
        if (root == _root && saved.SequenceEqual(_saved)) return;
        (_root, _saved, _chosen) = (root, saved, 0);
        Show(root);
    }

    void Show(string root)
    {
        _report = _chosen < _saved.Count ? BuildReport.Load(_saved[_chosen]) : null;
        _before = _chosen + 1 < _saved.Count ? BuildReport.Load(_saved[_chosen + 1]) : null;
        _kinds = _report?.ByKind() ?? [];
        _changes = _report is not null && _before is not null ? _report.Since(_before) : [];
        _savings = null;
    }

    void DrawKinds(Gui gui, BuildReport report)
    {
        foreach (var (kind, size, count) in _kinds)
        {
            var part = report.Total > 0 ? size / (float)report.Total : 0;
            gui.ShareBar($"{kind}##kind", part, $"{BuildReport.Size(size)}  ·  {part * 100:0.#}%  ·  {count} file{(count == 1 ? "" : "s")}");
        }
    }

    void DrawFiles(Gui gui, string root, BuildReport report)
    {
        gui.SearchField("##find", ref _filter, "Find files (engine to see the engine's own)", 80);
        var words = _filter.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var shown = report.Files.Where(f => words.Length == 0 ? BuildReport.IsGame(f.Path) : words.All(w => f.Path.Contains(w, StringComparison.OrdinalIgnoreCase))).Take(200).ToList();
        if (shown.Count == 0) gui.Text("Nothing like that in this build.", TextTone.Muted);
        foreach (var file in shown) FileRow(gui, root, file.Path, BuildReport.Size(file.Size));
        if (shown.Count == 200) gui.Text("The 200 largest are shown.", TextTone.Muted);
    }

    void FileRow(Gui gui, string root, string path, string size, TextTone tone = TextTone.Normal)
    {
        if (gui.Selectable($"{size,9}   {path}##{path}", false, tone) && File.Exists(Path.Combine(root, path))) Editor.Selection.Select(new ProjectItem(Path.Combine(root, path)));
    }

    void DrawChanges(Gui gui)
    {
        if (_before is null) { gui.Text("There is no build before this one to compare with.", TextTone.Muted); return; }
        if (_changes.Count == 0) { gui.Text("Every file is the same size as in the build before.", TextTone.Muted); return; }
        foreach (var (path, before, now) in _changes.Take(200))
        {
            var what = before == 0 ? "new" : now == 0 ? "gone" : $"was {BuildReport.Size(before)}";
            gui.Text($"{(now > before ? "+" : "")}{BuildReport.Size(now - before)}   {path}   ({what})", now > before ? TextTone.Warning : TextTone.Success);
        }
        if (_changes.Count > 200) gui.Text($"and {_changes.Count - 200} smaller changes.", TextTone.Muted);
    }

    void DrawSavings(Gui gui, string root, BuildReport report)
    {
        if (_savings is null)
        {
            AssetUsage.Refresh();
            var unused = AssetUsage.Unused(root).ToHashSet(StringComparer.Ordinal);
            _savings = ([.. report.Files.Where(f => unused.Contains(f.Path))], BuildReport.Duplicates(root, report.Files));
        }
        var (nobody, same) = _savings.Value;
        var leftOut = LeftOut.Load(root);
        using (gui.Bold()) gui.Text($"Nothing refers to these ({BuildReport.Size(nobody.Sum(f => f.Size))})");
        gui.Paragraph("They can stay in the project and be left out of builds. Look before you do: a script may load one by a name it puts together itself, and a model finds its textures by name.", TextTone.Muted);
        var could = nobody.Where(f => !LeftOut.Covers(leftOut, f.Path)).ToList();
        if (could.Count == 0) gui.Text("None.", TextTone.Muted);
        else if (gui.Button($"Leave All {could.Count} Out")) LeftOut.Set(Editor, root, [.. could.Select(f => f.Path)], true);
        foreach (var file in could.Take(200))
        {
            using var id = gui.Id(file.Path);
            if (gui.Button("Leave Out")) LeftOut.Set(Editor, root, [file.Path], true);
            gui.SameLine();
            FileRow(gui, root, file.Path, BuildReport.Size(file.Size));
        }

        if (leftOut.Count > 0)
        {
            gui.Space();
            using (gui.Bold()) gui.Text("Left out from the next build on");
            foreach (var path in leftOut)
            {
                using var id = gui.Id($"out:{path}");
                if (gui.Button("Put Back")) LeftOut.Set(Editor, root, [path], false);
                gui.SameLine();
                gui.Text(path);
            }
        }

        gui.Space();
        using (gui.Bold()) gui.Text($"The same file more than once ({BuildReport.Size(same.Sum(d => d.Size * (d.Paths.Count - 1)))})");
        if (same.Count == 0) gui.Text("None.", TextTone.Muted);
        foreach (var (size, paths) in same.Take(100)) gui.Text($"{BuildReport.Size(size)} each: {string.Join(", ", paths)}");
    }
}
