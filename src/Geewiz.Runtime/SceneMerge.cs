using System.Text.Json;
using System.Text.Json.Nodes;

namespace Geewiz;

/// <summary>The outcome of a three-way merge: the merged file, and the things both sides changed differently (where "ours" was kept).</summary>
public sealed record MergeResult(string Json, IReadOnlyList<string> Conflicts)
{
    public bool IsClean => Conflicts.Count == 0;
}

/// <summary>
/// Merges two edited versions of a scene or prefab file by what is in them, not by lines: objects are found by their id, so two people who
/// move different objects, change different fields of the same one, or add objects in the same place never conflict, and an object moved
/// to a new parent on one side still takes the other side's edits. Only a field both sides changed differently, or an object one side
/// deleted and the other edited, is a conflict (the merge keeps "ours" and says where).
/// </summary>
public static class SceneMerge
{
    /// <summary>The key for the top level in the table of children (no object has an empty id).</summary>
    const string Top = "";

    static readonly JsonSerializerOptions Write = new() { WriteIndented = true };

    /// <summary>Merges <paramref name="ours"/> and <paramref name="theirs"/>, two edits of <paramref name="baseJson"/> (the version they both started from).</summary>
    /// <exception cref="InvalidDataException">One of the files isn't a scene or prefab with object ids.</exception>
    public static MergeResult Merge(string baseJson, string oursJson, string theirsJson)
    {
        var baseDoc = Parse(baseJson, "the common ancestor");
        var ours = Parse(oursJson, "ours");
        var theirs = Parse(theirsJson, "theirs");
        var conflicts = new List<string>();

        var merged = (JsonObject)MergeObjects(baseDoc.Rest, ours.Rest, theirs.Rest, "", conflicts);
        var flat = new Flat(baseDoc.Entities, ours.Entities, theirs.Entities);
        var (survivors, parents) = MergeEntities(flat, conflicts);

        var ids = survivors.Keys.ToHashSet();
        var children = ChildOrder(flat, survivors, parents, ids, conflicts);
        JsonObject Build(string id)
        {
            var node = (JsonObject)survivors[id].DeepClone();
            node["children"] = new JsonArray([.. children.GetValueOrDefault(id, []).Select(c => (JsonNode)Build(c))]);
            return node;
        }
        var roots = children.GetValueOrDefault(Top, []);
        if (ours.IsPrefab)
        {
            if (roots.Count != 1) conflicts.Add($"the prefab ended up with {roots.Count} root objects");
            merged["root"] = roots.Count > 0 ? Build(roots[0]) : null;
        }
        else merged["roots"] = new JsonArray([.. roots.Select(r => (JsonNode)Build(r))]);

        // Put the document's own properties back in the order the file had them (roots/root where it was).
        var ordered = new JsonObject();
        foreach (var key in ours.KeyOrder.Concat(theirs.KeyOrder).Concat(baseDoc.KeyOrder).Distinct())
            if (merged.TryGetPropertyValue(key, out var value)) { merged.Remove(key); ordered[key] = value; }
        foreach (var (key, value) in merged.ToList()) { merged.Remove(key); ordered[key] = value; }
        return new MergeResult(ordered.ToJsonString(Write) + (oursJson.EndsWith('\n') ? "\n" : ""), conflicts);
    }

    // ---------------------------------------------------------------- reading

    sealed record Document(JsonObject Rest, Dictionary<string, Entry> Entities, List<string> KeyOrder, bool IsPrefab);

    /// <summary>One object: where it is, and everything about it except its children.</summary>
    sealed record Entry(string? Parent, JsonObject Props, int Index);

    static Document Parse(string json, string which)
    {
        JsonObject root;
        try { root = JsonNode.Parse(json) as JsonObject ?? throw new InvalidDataException($"{which}: not a scene or prefab file."); }
        catch (JsonException e) { throw new InvalidDataException($"{which}: {e.Message}"); }

        var rest = (JsonObject)root.DeepClone();
        var entities = new Dictionary<string, Entry>(StringComparer.Ordinal);
        var isPrefab = root["root"] is JsonObject;
        if (isPrefab) { rest.Remove("root"); Collect(root["root"]!.AsObject(), null, 0, entities, which); }
        else if (root["roots"] is JsonArray array)
        {
            rest.Remove("roots");
            for (var i = 0; i < array.Count; i++) Collect(array[i]?.AsObject() ?? throw new InvalidDataException($"{which}: an object is empty."), null, i, entities, which);
        }
        else throw new InvalidDataException($"{which}: no \"roots\" or \"root\": not a scene or prefab file.");
        return new Document(rest, entities, [.. root.Select(p => p.Key)], isPrefab);
    }

    static void Collect(JsonObject node, string? parent, int index, Dictionary<string, Entry> into, string which)
    {
        var id = node["id"]?.GetValue<string>() ?? throw new InvalidDataException($"{which}: an object has no id, so it can't be merged by what it is.");
        if (into.ContainsKey(id)) throw new InvalidDataException($"{which}: two objects share the id {id}.");
        var props = (JsonObject)node.DeepClone();
        if (props.ContainsKey("children")) props["children"] = null;   // a placeholder: the children are put back where the key was
        into[id] = new Entry(parent, props, index);
        var children = node["children"] as JsonArray ?? [];
        for (var i = 0; i < children.Count; i++) Collect(children[i]?.AsObject() ?? throw new InvalidDataException($"{which}: an object is empty."), id, i, into, which);
    }

    sealed record Flat(Dictionary<string, Entry> Base, Dictionary<string, Entry> Ours, Dictionary<string, Entry> Theirs);

    // ---------------------------------------------------------------- objects

    /// <summary>The objects that exist after the merge, each with its merged fields, and where each one is.</summary>
    static (Dictionary<string, JsonObject> Props, Dictionary<string, string?> Parents) MergeEntities(Flat flat, List<string> conflicts)
    {
        var result = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        var parents = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var id in flat.Ours.Keys.Concat(flat.Theirs.Keys).Concat(flat.Base.Keys).Distinct())
        {
            flat.Base.TryGetValue(id, out var b);
            flat.Ours.TryGetValue(id, out var o);
            flat.Theirs.TryGetValue(id, out var t);
            var name = (o ?? t ?? b)!.Props["name"]?.GetValue<string>() ?? id;
            var where = $"{name} ({id[..Math.Min(8, id.Length)]})";

            Entry? keep;
            if (o is null && t is null) continue;                                                  // deleted on both sides
            if (b is not null && o is null)                                                        // deleted by ours
            {
                if (Same(b.Props, t!.Props) && b.Parent == t.Parent) continue;
                conflicts.Add($"{where}: deleted on our side but changed on theirs; kept");
                keep = t;
            }
            else if (b is not null && t is null)                                                   // deleted by theirs
            {
                if (Same(b.Props, o!.Props) && b.Parent == o.Parent) continue;
                conflicts.Add($"{where}: deleted on their side but changed on ours; kept");
                keep = o;
            }
            else keep = o ?? t;                                                                    // present on at least one side with the same id

            JsonObject props;
            string? parent;
            if (o is not null && t is not null)
            {
                props = (JsonObject)MergeObjects(b?.Props ?? new JsonObject(), o.Props, t.Props, where, conflicts, hasBase: b is not null);
                parent = Pick(b?.Parent, o.Parent, t.Parent, where + " parent", conflicts, hasBase: b is not null);
            }
            else (props, parent) = ((JsonObject)keep!.Props.DeepClone(), keep.Parent);
            result[id] = props;
            parents[id] = parent;
        }
        return (result, parents);
    }

    static string? Pick(string? b, string? o, string? t, string where, List<string> conflicts, bool hasBase)
    {
        if (o == t) return o;
        if (hasBase && o == b) return t;
        if (hasBase && t == b) return o;
        conflicts.Add($"{where}: moved to different places on each side; kept ours");
        return o;
    }

    /// <summary>The children of each object (null: the top level), in order, with anything left without a parent put at the top level.</summary>
    static Dictionary<string, List<string>> ChildOrder(Flat flat, Dictionary<string, JsonObject> survivors, Dictionary<string, string?> parents, HashSet<string> ids, List<string> conflicts)
    {
        string? ParentOf(string id) => parents.GetValueOrDefault(id);

        // Orphans: the parent was deleted, or two moves made a loop.
        foreach (var id in survivors.Keys.ToList())
        {
            if (ParentOf(id) is { } parent && !ids.Contains(parent))
            {
                conflicts.Add($"{Name(survivors[id], id)}: its parent was deleted; moved to the top level");
                parents[id] = null;
            }
        }
        foreach (var id in survivors.Keys.ToList())
        {
            var seen = new HashSet<string> { id };
            for (var p = ParentOf(id); p is not null; p = ParentOf(p))
            {
                if (seen.Add(p)) continue;
                conflicts.Add($"{Name(survivors[id], id)}: both sides moved things into each other; moved to the top level");
                parents[id] = null;
                break;
            }
        }

        var result = new Dictionary<string, List<string>>();
        foreach (var group in survivors.Keys.GroupBy(ParentOf))
        {
            var parent = group.Key;
            var members = group.ToHashSet();
            List<string> Sequence(Dictionary<string, Entry> side) =>
                [.. side.Where(e => e.Value.Parent == parent && members.Contains(e.Key)).OrderBy(e => e.Value.Index).Select(e => e.Key)];
            var (b, o, t) = (Sequence(flat.Base), Sequence(flat.Ours), Sequence(flat.Theirs));

            // The side that reordered wins; when only theirs did, take theirs.
            var ours = o.SequenceEqual(b.Where(o.Contains));
            var (primary, other) = ours && !t.SequenceEqual(b.Where(t.Contains)) ? (t, o) : (o, t);
            var order = primary.ToList();
            foreach (var id in members.Where(m => !order.Contains(m)).OrderBy(m => other.IndexOf(m) is var i && i >= 0 ? i : int.MaxValue))
            {
                var at = other.IndexOf(id);
                var after = at > 0 ? other.Take(at).LastOrDefault(order.Contains) : null;
                var position = after is null ? (at > 0 ? order.Count : 0) : order.IndexOf(after) + 1;
                // Two additions in the same place: the one already there stays first, so the result doesn't depend on which side is which.
                while (after is not null && position < order.Count && !b.Contains(order[position])) position++;
                order.Insert(position, id);
            }
            order.AddRange(members.Where(m => !order.Contains(m)).OrderBy(m => m, StringComparer.Ordinal));   // moved in on neither side's list
            result[parent ?? Top] = order;
        }
        if (!result.ContainsKey(Top)) result[Top] = [];
        return result;
    }

    static string Name(JsonObject props, string id) => props["name"]?.GetValue<string>() ?? id;

    // ---------------------------------------------------------------- values

    static bool Same(JsonNode? a, JsonNode? b) => JsonNode.DeepEquals(a, b);

    /// <summary>
    /// Three-way merge of two JSON values. Objects merge field by field; the <c>components</c> list merges by each component's kind;
    /// anything else (a number, a list of keys) is taken whole from the side that changed it.
    /// </summary>
    static JsonNode? MergeNode(JsonNode? b, JsonNode? o, JsonNode? t, string path, List<string> conflicts, bool hasBase)
    {
        if (Same(o, t)) return o?.DeepClone();
        if (hasBase && Same(b, o)) return t?.DeepClone();
        if (hasBase && Same(b, t)) return o?.DeepClone();
        if (o is JsonObject oo && t is JsonObject to) return MergeObjects(b as JsonObject ?? new JsonObject(), oo, to, path, conflicts, hasBase && b is JsonObject);
        conflicts.Add($"{path}: changed on both sides; kept ours");
        return o?.DeepClone();
    }

    static JsonNode MergeObjects(JsonNode b, JsonNode o, JsonNode t, string path, List<string> conflicts, bool hasBase = true)
    {
        var (bo, oo, to) = (b as JsonObject ?? new JsonObject(), (JsonObject)o, (JsonObject)t);
        var result = new JsonObject();
        var keys = oo.Select(p => p.Key).Concat(to.Select(p => p.Key)).Distinct().ToList();
        foreach (var key in bo.Select(p => p.Key)) if (!keys.Contains(key)) keys.Add(key);
        foreach (var key in keys)
        {
            var (bv, ov, tv) = (bo[key], oo[key], to[key]);
            var present = oo.ContainsKey(key) || to.ContainsKey(key);
            if (!present) continue;                                                      // gone on both sides
            var where = path.Length == 0 ? key : $"{path}.{key}";
            JsonNode? merged;
            if (key == "components" && ov is JsonArray oa && tv is JsonArray ta && (bv is null or JsonArray) && !Same(ov, tv))
                merged = MergeComponents(bv as JsonArray ?? [], oa, ta, where, conflicts, hasBase && bv is not null);
            else if (!oo.ContainsKey(key) || !to.ContainsKey(key))
            {
                // Added by one side, or removed by one side.
                var hadIt = bo.ContainsKey(key);
                var side = oo.ContainsKey(key) ? ov : tv;
                var otherSide = oo.ContainsKey(key) ? "ours" : "theirs";
                if (!hadIt || !hasBase) merged = side?.DeepClone();
                else if (Same(bv, side)) continue;                                       // removed by the other side, untouched here
                else { conflicts.Add($"{where}: removed on {(otherSide == "ours" ? "their" : "our")} side but changed on the other; kept"); merged = side?.DeepClone(); }
            }
            else merged = MergeNode(bv, ov, tv, where, conflicts, hasBase && bo.ContainsKey(key));
            result[key] = merged;
        }
        return result;
    }

    /// <summary>Components are found by kind (a script by its name), so each side's additions, removals and edits meet up, whatever the order.</summary>
    static JsonNode MergeComponents(JsonArray b, JsonArray o, JsonArray t, string path, List<string> conflicts, bool hasBase)
    {
        static string Key(JsonNode? c) => c is JsonObject x ? $"{x["type"]?.GetValue<string>()}:{x["script"]?.GetValue<string>()}" : "?";
        // The component list can contain multiple shapes and constraints.
        // Match their occurrence within each kind, as prefab overrides do.
        static Dictionary<string, JsonNode?> Index(JsonArray a)
        {
            var entries = new Dictionary<string, JsonNode?>();
            var counts = new Dictionary<string, int>();
            foreach (var component in a)
            {
                var key = Key(component);
                var n = counts.GetValueOrDefault(key) + 1;
                counts[key] = n;
                entries.Add(n == 1 ? key : $"{key}#{n}", component);
            }
            return entries;
        }
        var (bi, oi, ti) = (Index(b), Index(o), Index(t));
        var order = oi.Keys.Union(ti.Keys);

        var result = new JsonArray();
        foreach (var key in order)
        {
            var (inO, inT, inB) = (oi.TryGetValue(key, out var ov), ti.TryGetValue(key, out var tv), bi.TryGetValue(key, out var bv));
            var where = $"{path}[{key.TrimEnd(':')}]";
            if (inO && inT) result.Add(MergeNode(bv, ov, tv, where, conflicts, hasBase && inB));
            else
            {
                var side = inO ? ov : tv;
                if (!inB || !hasBase) result.Add(side?.DeepClone());                      // added by one side
                else if (Same(bv, side)) continue;                                        // removed by the other, untouched here
                else { conflicts.Add($"{where}: removed on one side but changed on the other; kept"); result.Add(side?.DeepClone()); }
            }
        }
        return result;
    }
}
