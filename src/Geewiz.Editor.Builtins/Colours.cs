using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Geewiz.Core;

namespace Geewiz.Editor.Builtins;

/// <summary>The colours rows and folders can have: ten with names, or any other as #RRGGBB.</summary>
public static class Palette
{
    public static readonly IReadOnlyList<(string Name, Vector4 Color)> Colours =
    [
        ("Red", Rgb(0xE0564F)), ("Orange", Rgb(0xE88B3A)), ("Yellow", Rgb(0xE3C341)), ("Green", Rgb(0x5DB85B)), ("Teal", Rgb(0x35B5A6)),
        ("Blue", Rgb(0x4A90E2)), ("Purple", Rgb(0x9A6BE0)), ("Pink", Rgb(0xE06AA8)), ("Brown", Rgb(0xA57B55)), ("Grey", Rgb(0x8C94A3)),
    ];

    static Vector4 Rgb(int hex) => new((hex >> 16 & 255) / 255f, (hex >> 8 & 255) / 255f, (hex & 255) / 255f, 1);

    /// <summary>The colour a saved name or #RRGGBB stands for, or null when it is neither.</summary>
    public static Vector4? Of(string? saved)
    {
        if (string.IsNullOrEmpty(saved)) return null;
        foreach (var (name, color) in Colours) if (string.Equals(name, saved, StringComparison.OrdinalIgnoreCase)) return color;
        return saved.Length == 7 && saved[0] == '#' && int.TryParse(saved.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex) ? Rgb(hex) : null;
    }

    public static string Hex(Vector4 color)
    {
        static int Byte(float v) => (int)MathF.Round(Math.Clamp(v, 0, 1) * 255);
        return $"#{Byte(color.X):X2}{Byte(color.Y):X2}{Byte(color.Z):X2}";
    }

    static readonly (string, Vector4)[] WithNone = [("No Colour", default), .. Colours];

    /// <summary>A row of colours to click, "no colour" first. Returns whether one was picked: <paramref name="picked"/> is its name, or null for no colour.</summary>
    public static bool Pick(Gui gui, string id, string? now, out string? picked)
    {
        var selected = now is null ? 0 : Colours.ToList().FindIndex(c => string.Equals(c.Name, now, StringComparison.OrdinalIgnoreCase)) + 1;
        if (now is not null && selected == 0) selected = -1;        // a colour of their own
        var clicked = gui.Swatches(id, WithNone, selected);
        picked = clicked > 0 ? Colours[clicked - 1].Name : null;
        return clicked >= 0;
    }

    /// <summary>For a menu: the row of colours, and "Other Colour" with a wheel under it. <paramref name="merge"/> is true while the wheel is being dragged.</summary>
    public static bool PickInMenu(Gui gui, string id, string? now, out string? picked, out bool merge)
    {
        merge = false;
        if (Pick(gui, id, now, out picked)) { gui.ClosePopup(); return true; }
        if (!gui.Menu($"Other Colour{id}")) return false;
        var color = Of(now) ?? Colours[5].Color;
        var changed = gui.ColorWheel($"{id}wheel", ref color, alpha: false);
        if (changed) (picked, merge) = (Hex(color), true);
        gui.EndMenu();
        return changed;
    }
}

/// <summary>
/// The project's colours, shared by everyone working on it (<c>ProjectSettings/Colors.json</c>): folders by path, folders by name wherever they are, and rules that colour objects in every
/// scene's Hierarchy. An object's own colour is in its scene instead (<see cref="Entity.Row"/>).
/// </summary>
public sealed class ProjectColours
{
    public const string File = "ProjectSettings/Colors.json";

    /// <summary>Colours every object it finds: <c>t:Light</c> has that component or script, <c>#enemy</c> has that tag, anything else is in the name.</summary>
    public sealed class Rule
    {
        public string Find { get; set; } = "";
        public string Color { get; set; } = "Blue";

        public bool Fits(Entity entity)
        {
            var find = Find.AsSpan().Trim();
            if (find.StartsWith("t:", StringComparison.OrdinalIgnoreCase))
            {
                var type = find[2..];
                foreach (var component in entity.Components) if (type.Equals(component.GetType().Name, StringComparison.OrdinalIgnoreCase)) return true;
                return false;
            }
            if (find.StartsWith("#")) return find.Length > 1 && entity.HasTag(find[1..].ToString());
            return find.Length > 0 && entity.Name.AsSpan().Contains(find, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>Folders by project path ("Assets/Textures").</summary>
    public SortedDictionary<string, string> Folders { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Every folder with this name, wherever it is.</summary>
    public SortedDictionary<string, string> FolderNames { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>For objects, in every scene. The first that fits is used.</summary>
    public List<Rule> Objects { get; set; } = [];

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    // ---------------------------------------------------------------- the one of the open project

    static string? _root;
    static ProjectColours _now = new();
    static DateTime _written;
    static long _checkedAt;
    [JsonIgnore] Dictionary<string, (Vector4 Color, bool Own)?> Found { get; } = new(StringComparer.Ordinal);

    /// <summary>The project's, read again when the file changes (someone else's colours arriving with git).</summary>
    public static ProjectColours Of(string? root)
    {
        if (root is null) return new ProjectColours();
        if (root == _root && Environment.TickCount64 - _checkedAt < 1000) return _now;
        _checkedAt = Environment.TickCount64;
        var path = Path.Combine(root, File);
        var written = System.IO.File.Exists(path) ? System.IO.File.GetLastWriteTimeUtc(path) : default;
        if (root == _root && written == _written) return _now;
        var last = root == _root ? _now : new ProjectColours();
        (_root, _written) = (root, written);
        try { _now = written == default ? new() : FromJson(System.IO.File.ReadAllText(path)); }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            Log.Warning($"Couldn't read {File}: {e.Message}");
            _now = last;
        }
        return _now;
    }

    static ProjectColours FromJson(string json)
    {
        var read = JsonSerializer.Deserialize<ProjectColours>(json, Json) ?? new();
        read.Folders = new(read.Folders ?? [], StringComparer.Ordinal);
        read.FolderNames = new(read.FolderNames ?? [], StringComparer.OrdinalIgnoreCase);
        read.Objects = [.. (read.Objects ?? []).Where(r => r is { Find: not null, Color: not null })];
        return read;
    }

    string ToJson() => JsonSerializer.Serialize(this, Json) + "\n";

    static void Save(string root, string json)
    {
        var path = Path.Combine(root, File);
        try
        {
            var now = FromJson(json);
            if (now.Folders.Count + now.FolderNames.Count + now.Objects.Count == 0) System.IO.File.Delete(path);    // nothing coloured: no file
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                System.IO.File.WriteAllText(path, json);
            }
            (_root, _now, _written) = (root, now, System.IO.File.Exists(path) ? System.IO.File.GetLastWriteTimeUtc(path) : default);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error($"Couldn't save {File}: {e.Message}"); }
    }

    sealed class Edit(string name, string root, string before, string after, bool merge) : IUndoableAction
    {
        string _after = after;
        long _at = Environment.TickCount64;
        public string Name => name;
        public void Do() => Save(root, _after);
        public void Undo() => Save(root, before);
        public bool TryMerge(IUndoableAction next)
        {
            if (!merge || next is not Edit { } edit || !edit.Merges || edit.Name != name || edit._at - _at > 1000) return false;
            (_after, _at) = (edit._after, edit._at);
            return true;
        }
        bool Merges => merge;
    }

    /// <summary>Changes the project's colours, undoably. <paramref name="merge"/>: part of a drag, one undo step with the last.</summary>
    public static void Change(IEditorContext editor, string name, Action<ProjectColours> change, bool merge = false)
    {
        if (editor.Project.Root is not { } root) return;
        var before = Of(root).ToJson();
        var changed = FromJson(before);
        change(changed);
        if (changed.ToJson() is var after && after != before) editor.Undo.Execute(new Edit(name, root, before, after, merge));
    }

    // ---------------------------------------------------------------- folders

    /// <summary>A folder's colour: its own, the one for its name, or that of the nearest folder above it with one (<c>Own</c> is false then).</summary>
    public (Vector4 Color, bool Own)? OfFolder(string relative)
    {
        if (Folders.Count + FolderNames.Count == 0) return null;
        if (Found.TryGetValue(relative, out var known)) return known;
        (Vector4, bool)? found = null;
        if (Palette.Of(Folders.GetValueOrDefault(relative)) is { } own) found = (own, true);
        else if (Palette.Of(FolderNames.GetValueOrDefault(relative[(relative.LastIndexOf('/') + 1)..])) is { } named) found = (named, true);
        else if (relative.LastIndexOf('/') is > 0 and var slash && OfFolder(relative[..slash]) is { } above) found = (above.Color, false);
        return Found[relative] = found;
    }

    /// <summary>A folder was moved or renamed: its colour, and those inside it, go along.</summary>
    internal static void Moved(string root, string from, string to)
    {
        var colours = Of(root);
        var inside = colours.Folders.Where(f => f.Key == from || f.Key.StartsWith(from + "/", StringComparison.Ordinal)).ToList();
        if (inside.Count == 0) return;
        var changed = FromJson(colours.ToJson());
        foreach (var (folder, color) in inside)
        {
            changed.Folders.Remove(folder);
            changed.Folders[to + folder[from.Length..]] = color;
        }
        Save(root, changed.ToJson());
    }

    /// <summary>The colour the rules give an object, or null.</summary>
    public Vector4? OfObject(Entity entity)
    {
        foreach (var rule in Objects) if (rule.Fits(entity)) return Palette.Of(rule.Color);
        return null;
    }

    /// <summary>Sets, changes or (with null) takes away the rule that finds exactly this.</summary>
    public void SetRule(string find, string? color)
    {
        var rule = Objects.Find(r => string.Equals(r.Find, find, StringComparison.OrdinalIgnoreCase));
        if (color is null) { if (rule is not null) Objects.Remove(rule); }
        else if (rule is not null) rule.Color = color;
        else Objects.Add(new Rule { Find = find, Color = color });
    }
}

/// <summary>Changing the look of objects' rows.</summary>
public static class RowLooks
{
    sealed class Edit(string name, IEditorContext editor, (Entity Entity, RowLook? Before, RowLook? After)[] rows, bool merge) : IUndoableAction
    {
        (Entity Entity, RowLook? Before, RowLook? After)[] _rows = rows;
        long _at = Environment.TickCount64;
        public string Name => name;
        public void Do() { foreach (var (entity, _, after) in _rows) entity.Row = after; editor.Scenes.MarkDirty(); }
        public void Undo() { foreach (var (entity, before, _) in _rows) entity.Row = before; editor.Scenes.MarkDirty(); }
        public bool TryMerge(IUndoableAction next)
        {
            if (!merge || next is not Edit edit || !edit.Merges || edit._at - _at > 1000 || !edit._rows.Select(r => r.Entity).SequenceEqual(_rows.Select(r => r.Entity))) return false;
            (_rows, _at) = ([.. _rows.Zip(edit._rows, (a, b) => (a.Entity, a.Before, b.After))], edit._at);
            return true;
        }
        bool Merges => merge;
    }

    /// <summary>Changes how objects' rows look, as one undo step.</summary>
    public static void Change(IEditorContext editor, string name, IEnumerable<Entity> objects, Func<RowLook, RowLook> change, bool merge = false)
    {
        var rows = objects.Select(e => (Entity: e, Before: e.Row, After: change(e.Row ?? new RowLook()) is var after && after == new RowLook() ? null : after)).Where(r => r.Before != r.After).ToArray();
        if (rows.Length > 0) editor.Undo.Execute(new Edit(name, editor, rows, merge));
    }

    /// <summary>The part of a row's menu about colours, for the selected objects.</summary>
    internal static void Menu(Gui gui, IEditorContext editor, Entity entity, IReadOnlyList<Entity> selected)
    {
        if (Palette.PickInMenu(gui, "##rowColour", entity.Row?.Color, out var picked, out var merge))
            Change(editor, picked is null ? "Remove Colour" : "Colour Row", selected, row => row with { Color = picked }, merge);
        var heading = entity.Row?.Heading == true;
        if (gui.MenuItem(heading ? "Stop Being a Heading" : "Make It a Heading")) Change(editor, heading ? "Stop Being a Heading" : "Make a Heading", selected, row => row with { Heading = !heading });

        if (editor.Project.Root is not { } root || !gui.Menu("Colour Everything Like It")) return;
        var colours = ProjectColours.Of(root);
        var finds = entity.Components.Select(c => (Label: $"With a {c.GetType().Name}", Find: $"t:{c.GetType().Name}"))
            .Concat(entity.Tags.Select(t => (Label: $"Tagged {t.Value}", Find: $"#{t.Value}")))
            .Append((Label: $"With \"{entity.Name}\" in the name", Find: entity.Name)).DistinctBy(f => f.Find).ToList();
        foreach (var (label, find) in finds)
        {
            if (!gui.Menu(label)) continue;
            var now = colours.Objects.Find(r => string.Equals(r.Find, find, StringComparison.OrdinalIgnoreCase))?.Color;
            if (Palette.Pick(gui, $"##rule:{find}", now, out var color)) ProjectColours.Change(editor, "Colour Everything Like It", c => c.SetRule(find, color));
            gui.EndMenu();
        }
        gui.EndMenu();
    }

    [MenuItem("GameObject/Heading", Order = 1)]
    static void HeadingItem(IEditorContext editor) => CreateHeading(editor);

    /// <summary>An empty object that is only a heading, to divide a long Hierarchy. Things can be put inside it too.</summary>
    public static Entity CreateHeading(IEditorContext editor) => editor.Scenes.CreateEntity("Heading", parent: null, e => e.Row = new RowLook("Grey", Heading: true));
}

/// <summary>Project Settings > Colours: the rules, all in one place.</summary>
static class ColourSettings
{
    public static void Draw(Gui gui, IEditorContext editor, string root)
    {
        var colours = ProjectColours.Of(root);
        gui.Paragraph("Right-click an object in the Hierarchy or a folder in the Project panel to colour just that one. These colour everything that fits, in every scene.", TextTone.Muted);
        using (gui.Bold()) gui.Text("Objects");
        gui.Paragraph("t:Light finds a component or script, #enemy a tag, anything else a part of the name. The first that fits is used; an object's own colour comes before them.", TextTone.Muted);
        for (var i = 0; i < colours.Objects.Count; i++)
        {
            using var id = gui.Id($"object{i}");
            var at = i;
            var find = colours.Objects[i].Find;
            if (gui.TextField("Finds", ref find, 80)) ProjectColours.Change(editor, "Change Colour Rule", c => c.Objects[at].Find = find, merge: true);
            // (no colour: the rule goes)
            if (Palette.Pick(gui, "##colour", colours.Objects[i].Color, out var picked))
                ProjectColours.Change(editor, picked is null ? "Remove Colour Rule" : "Change Colour Rule", c => { if (picked is null) c.Objects.RemoveAt(at); else c.Objects[at].Color = picked; });
        }
        if (gui.Button("Add a Rule##objects")) ProjectColours.Change(editor, "Add Colour Rule", c => c.Objects.Add(new() { Find = "t:Light", Color = "Yellow" }));

        gui.Space();
        using (gui.Bold()) gui.Text("Folders");
        if (colours.Folders.Count + colours.FolderNames.Count == 0) gui.Text("None are coloured.", TextTone.Muted);
        foreach (var (name, color) in colours.FolderNames.ToList())
        {
            using var id = gui.Id($"name:{name}");
            gui.Text($"Every folder called {name}");
            if (Palette.Pick(gui, "##colour", color, out var picked)) ProjectColours.Change(editor, "Colour Folders", c => { if (picked is null) c.FolderNames.Remove(name); else c.FolderNames[name] = picked; });
        }
        foreach (var (folder, color) in colours.Folders.ToList())
        {
            using var id = gui.Id($"folder:{folder}");
            gui.Text(folder);
            if (Palette.Pick(gui, "##colour", color, out var picked)) ProjectColours.Change(editor, "Colour Folder", c => { if (picked is null) c.Folders.Remove(folder); else c.Folders[folder] = picked; });
        }
        gui.Paragraph($"Saved in {ProjectColours.File}.", TextTone.Muted);
    }
}
