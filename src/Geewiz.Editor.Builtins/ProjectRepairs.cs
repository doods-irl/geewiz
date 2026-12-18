using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Geewiz.Editor.Builtins;

/// <summary>Detached previews of saved project files. Never resave a whole deserialized scene.</summary>
public sealed class ProjectRepairs
{
    public sealed record Change(string File, byte[] Before, byte[] After, string[] Details);
    public sealed record Batch(string Root, Change[] Files, string? Missing = null, string? Replacement = null);
    static readonly EnumerationOptions Walk = new() { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
    static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true };

    static string Safe(string root, string relative)
    {
        if (Path.IsPathRooted(relative) || relative.Contains('\\') || relative.Split('/').Any(p => p is ".." or "." or ""))
            throw new IOException($"Invalid project path {relative}");
        var path = root;
        foreach (var part in relative.Split('/'))
        {
            path = Path.Combine(path, part);
            if (new FileInfo(path).LinkTarget != null) throw new IOException($"Linked path skipped · {relative}");
        }
        return path;
    }

    public static string[] Candidates(string root,string missing) =>
        Directory.EnumerateFiles(Safe(root,"Assets"),"*",Walk)
            .Where(f=>string.Equals(Path.GetExtension(f),Path.GetExtension(missing),StringComparison.OrdinalIgnoreCase))
            .Select(f=>Path.GetRelativePath(root,f).Replace('\\','/'))
            .OrderByDescending(f=>string.Equals(Path.GetFileName(f),Path.GetFileName(missing),StringComparison.OrdinalIgnoreCase))
            .ThenBy(f=>f).ToArray();

    static void ValidateLink(string root,string missing,string? replacement)
    {
        if (!missing.StartsWith("Assets/",StringComparison.Ordinal) || replacement == null ||
            !replacement.StartsWith("Assets/",StringComparison.Ordinal) ||
            !string.Equals(Path.GetExtension(missing),Path.GetExtension(replacement),StringComparison.OrdinalIgnoreCase)
            || File.Exists(Safe(root,missing)) || !File.Exists(Safe(root,replacement)))
            throw new IOException("Check that the old asset is missing and its replacement exists with the same extension.");
    }

    public static Batch Preview(string root, List<string> skipped, string? missing = null, string? replacement = null)
    {
        if (missing != null) ValidateLink(root,missing,replacement);
        var changes = new List<Change>();
        var files = Directory.EnumerateFiles(Safe(root,"Assets"),"*",Walk);
        var settings = Safe(root,"ProjectSettings");
        if (missing != null && Directory.Exists(settings))
            files = files.Concat(Directory.EnumerateFiles(settings,"*.json",Walk));
        foreach (var file in files.Order())
        {
            var relative = Path.GetRelativePath(root,file).Replace('\\','/');
            var ext = Path.GetExtension(file).ToLowerInvariant();
            if (ext is not (".scene" or ".prefab") && !(missing != null &&
                (ext == ".preset" || relative.StartsWith("ProjectSettings/")))) continue;
            try
            {
                var bytes = File.ReadAllBytes(file);
                using var reader = new StreamReader(new MemoryStream(bytes),new UTF8Encoding(false,true));
                var text = reader.ReadToEnd();
                var json = JsonNode.Parse(text) ?? throw new JsonException("Empty file");
                var details = new List<string>();
                if (missing != null)
                {
                    void Relink(JsonNode? node)
                    {
                        if (node is JsonObject obj) foreach (var child in obj.ToArray()) Relink(child.Value);
                        else if (node is JsonArray array) foreach (var child in array.ToArray()) Relink(child);
                        else if (node is JsonValue value && value.TryGetValue<string>(out var path) && path == missing)
                        {
                            details.Add($"{node.GetPath()} · {missing} → {replacement}");
                            node.ReplaceWith(replacement!);
                        }
                    }
                    Relink(json);
                }
                else if (json["base"] == null)
                {
                    var roots = ext == ".scene" ? json["roots"]!.AsArray() : new JsonArray(json["root"]!.DeepClone());
                    var scene = SceneFile.Deserialize(ext == ".scene" ? text : new JsonObject { ["roots"] = roots.DeepClone() }.ToJsonString());
                    var byId = scene.All().ToDictionary(e=>e.Id);
                    var fixes = RepairPreview.Plan(scene).ToLookup(i=>i.Owner.Id);
                    void Visit(JsonNode? node)
                    {
                        if (node?["id"] == null || !byId.TryGetValue(node["id"]!.GetValue<Guid>(),out var entity)) return;
                        // Prefab instances must be edited at their source, keeping overrides intact.
                        if (entity.Get<PrefabInstance>() != null) return;
                        foreach (var fix in fixes[entity.Id])
                        {
                            var parts = node["components"]!.AsArray();
                            JsonNode Part(string kind) => parts.Single(c=>c?["type"]?.GetValue<string>() == kind)!;
                            if (fix.Action == RepairPreview.Fix.ResetMass) Part("Rigidbody")["mass"] = 1;
                            else if (fix.Action == RepairPreview.Fix.ClearSelfBack) Part("UIMenu")["backMenu"] = "";
                            else
                            {
                                var temp = new Scene();
                                temp.Create("Repair").Add(RepairPreview.ComponentFor(fix)!);
                                parts.Add(JsonNode.Parse(SceneFile.Serialize(temp))!["roots"]![0]!["components"]![0]!.DeepClone());
                            }
                            details.Add($"{ProjectCheck.PathOf(entity)} · {fix.Description}");
                        }
                        if (node["children"] is JsonArray children) foreach (var child in children) Visit(child);
                    }
                    foreach (var node in roots) Visit(node);
                    if (ext == ".prefab" && details.Count > 0) json["root"] = roots[0]!.DeepClone();
                }
                if (details.Count == 0) continue;
                var after = json.ToJsonString(Pretty) + "\n";
                if (ext == ".scene") SceneFile.Deserialize(after);
                if (text.Contains("\r\n")) after = after.ReplaceLineEndings("\r\n");
                changes.Add(new(relative,bytes,Encoding.UTF8.GetBytes(after),details.ToArray()));
            }
            catch (Exception e) { skipped.Add($"{relative} · {e.Message}"); }
        }
        return new(root,changes.ToArray(),missing,replacement);
    }

    public static (string Backup, Batch Reverse) Commit(Batch plan)
    {
        if (plan.Missing != null) ValidateLink(plan.Root,plan.Missing,plan.Replacement);
        if (plan.Files.Length == 0) throw new IOException("Select files first.");
        string Check(Change change)
        {
            if (!change.File.StartsWith("Assets/") && !change.File.StartsWith("ProjectSettings/")) throw new IOException("Outside project data.");
            var path = Safe(plan.Root,change.File);
            if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(change.Before) ||
                CodeDocuments.All.Any(d=>d.Path == path && d.IsDirty)) throw new IOException($"{change.File} changed. Preview again.");
            return path;
        }
        foreach (var c in plan.Files) Check(c);
        var backup = Safe(plan.Root,$".geewiz-repairs/{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}");
        foreach (var c in plan.Files)
        {
            var save = Path.Combine(backup,c.File);
            Directory.CreateDirectory(Path.GetDirectoryName(save)!);
            File.WriteAllBytes(save,c.Before);
        }
        var done = new Stack<Change>();
        void Write(Change c)
        {
            var path = Check(c);
            var temp = path + $".{Guid.NewGuid():N}.tmp";
            try
            {
                File.WriteAllBytes(temp,c.After);
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temp,File.GetUnixFileMode(path));
                File.Move(temp,Check(c),true);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        try
        {
            foreach (var c in plan.Files)
            {
                Write(c);
                done.Push(c with { Before=c.After, After=c.Before });
            }
        }
        catch (Exception e)
        {
            var failed = new List<string>();
            foreach (var undo in done)
                try { Write(undo); } catch { failed.Add(undo.File); }
            throw new IOException($"{e.Message} · Backup {backup} · {failed.Count} files need manual recovery.",e);
        }
        return (backup,new(plan.Root,done.ToArray()));
    }
}
