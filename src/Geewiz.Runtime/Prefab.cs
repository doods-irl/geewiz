using System.Text.Json;
using System.Text.Json.Nodes;
using Geewiz.Core;

namespace Geewiz;

/// <summary>
/// Marks the root of a prefab instance. Every entity in the instance has a <see cref="Entity.PrefabId"/>
/// linking it to its entity in the prefab file. Fields the instance changed are its overrides: they're kept
/// when the prefab changes; everything else follows the prefab.
/// </summary>
public sealed class PrefabInstance : Component
{
    /// <summary>The prefab file, project-relative ("Assets/Prefabs/Enemy.prefab").</summary>
    public string Prefab { get; set; } = "";

    /// <summary>
    /// The instance's overrides as of the last save: "entity id/field path" → value (null: the field is absent).
    /// Lets prefab changes made while the scene was closed reach the instance without losing its changes.
    /// </summary>
    public Dictionary<string, JsonElement?> Overrides { get; set; } = [];
}

/// <summary>
/// Prefabs: an entity tree saved as a .prefab file, placed into scenes as linked instances.
/// <list type="bullet">
/// <item>Instances follow their prefab: change the prefab and every instance changes, except the fields
/// that instance overrides (changed itself).</item>
/// <item>An instance's own additions (components or child objects the prefab doesn't have) are kept.</item>
/// <item>Nested instances keep their own links and refresh recursively. Variants store only their changes over a base prefab.</item>
/// </list>
/// </summary>
public static class Prefabs
{
    public const string Extension = ".prefab";

    /// <summary>The open project's folder, for finding prefab files. Set by the editor.</summary>
    public static string? ProjectRoot { get; set; }

    sealed record Cached(JsonObject Root, DateTime Written, long CheckedAt, int Version);
    static readonly Dictionary<string, Cached> Files = new(StringComparer.Ordinal); // by full path
    static int _versions;

    // ---------------------------------------------------------------- files

    /// <summary>
    /// The prefab's root entity as JSON (a fresh copy each call), and a number that changes whenever the file
    /// does; null if there's no such prefab. Files are re-read when they change (checked at most twice a second).
    /// </summary>
    public static (JsonObject Root, int Version)? Load(string reference) => Load(reference, new HashSet<string>(StringComparer.Ordinal));

    static (JsonObject Root, int Version)? Load(string reference, HashSet<string> chain)
    {
        if (ProjectRoot is not { } root) return null;
        if (chain.Count >= 128 || !chain.Add(Path.GetFullPath(Path.Combine(root, reference)))) return null;
        var path = Path.Combine(root, reference.Replace('/', Path.DirectorySeparatorChar));
        var now = Environment.TickCount64;
        lock (Files)
        {
            if (Files.TryGetValue(path, out var cached) && now - cached.CheckedAt < 500)
                return ((JsonObject)cached.Root.DeepClone(), cached.Version);
            if (!File.Exists(path))
            {
                Files.Remove(path);
                return null;
            }
            var written = File.GetLastWriteTimeUtc(path);
            if (cached is not null && cached.Written == written)
            {
                Files[path] = cached with { CheckedAt = now };
                return ((JsonObject)cached.Root.DeepClone(), cached.Version);
            }
            try
            {
                var file = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
                if (file?["root"] is not JsonObject entity) throw new JsonException("No \"root\" entity.");
                var basePrefab = file["base"]?.GetValue<string>();
                var isVariant = !string.IsNullOrWhiteSpace(basePrefab);
                if (isVariant)
                {
                    if (Load(basePrefab!, chain) is not var (baseRoot, _)) throw new JsonException($"The base prefab {basePrefab} couldn't be read.");
                    var snapshot = FromNode((JsonObject)entity.DeepClone());
                    var overrides = file["overrides"]?.Deserialize<Dictionary<string, JsonElement?>>(SceneFile.Options) ?? [];
                    entity = ToNode(Rebuild(snapshot, baseRoot, overrides));
                }
                // Variants are deliberately re-resolved after the cache window: their own timestamp doesn't change when their base does.
                Files[path] = new Cached(entity, isVariant ? DateTime.MinValue : written, now, ++_versions);
                return ((JsonObject)entity.DeepClone(), _versions);
            }
            catch (Exception e) when (e is JsonException or IOException)
            {
                Log.Warning($"Couldn't read the prefab {reference}: {e.Message}");
                Files.Remove(path);
                return null;
            }
        }
    }

    static void Write(string reference, JsonObject root, JsonObject? previous = null)
    {
        var path = Path.Combine(ProjectRoot ?? throw new InvalidOperationException("No project is open."), reference.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var file = new JsonObject { ["format"] = 1, ["root"] = root.DeepClone() };
        // Applying an instance of a variant must preserve inheritance, including
        // the mapping from variant object IDs to the corresponding base objects.
        if (previous != null && JsonNode.Parse(File.ReadAllText(path))?["base"]?.GetValue<string>() is { Length: > 0 } parent)
        {
            if (Load(parent) is not var (baseRoot, _)) throw new InvalidOperationException($"Cannot resolve base prefab {parent}.");
            var ids = Walk(previous).Where(n => n["prefabId"] != null)
                .ToDictionary(n => n["id"]!.GetValue<string>(), n => n["prefabId"]!.GetValue<string>());
            foreach (var n in Walk(root))
                if (ids.TryGetValue(n["id"]!.GetValue<string>(), out var id)) n["prefabId"] = id;
            var mapped = root.DeepClone().AsObject();
            Remap(mapped, ids);
            var bases = Walk(baseRoot).ToDictionary(n => n["id"]!.GetValue<string>());
            var changes = new JsonObject();
            foreach (var n in Walk(mapped))
            {
                if (n["prefabId"]?.GetValue<string>() is not { } id || !bases.TryGetValue(id, out var original)) continue;
                var mine = Flatten(n);
                var theirs = Flatten(original);
                var components = ComponentKeys(original);
                foreach (var key in mine.Keys.Union(theirs.Keys))
                {
                    if (key.StartsWith("components/", StringComparison.Ordinal) && !components.Contains(key.Split('/')[1])) continue;
                    if (mine.GetValueOrDefault(key) == theirs.GetValueOrDefault(key)) continue;
                    changes[$"{id}/{key}"] = mine.TryGetValue(key, out var json) ? JsonNode.Parse(json) : null;
                }
            }
            file["base"] = parent;
            file["overrides"] = changes;
            file["root"] = root.DeepClone();
        }
        var temp = path + ".tmp";
        File.WriteAllText(temp, file.ToJsonString(SceneFile.Options) + "\n");
        File.Move(temp, path, overwrite: true);
        lock (Files)
        {
            Files.Remove(path);
            // A base edit must also invalidate its derived snapshots in this frame.
            foreach (var key in Files.Where(pair => pair.Value.Written == DateTime.MinValue).Select(pair => pair.Key).ToArray())
                Files.Remove(key);
        }
    }

    /// <summary>A prefab's path by its name ("Enemy" → "Assets/Prefabs/Enemy.prefab"), searching Assets/; null if none.</summary>
    public static string? FindByName(string name)
    {
        if (ProjectRoot is not { } root || !Directory.Exists(Path.Combine(root, "Assets"))) return null;
        var file = Directory.EnumerateFiles(Path.Combine(root, "Assets"), name + Extension, SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal).FirstOrDefault();
        return file is null ? null : Path.GetRelativePath(root, file).Replace('\\', '/');
    }

    // ---------------------------------------------------------------- making and placing

    /// <summary>
    /// Saves <paramref name="source"/> (and its children) as a new prefab file and turns it into an instance
    /// of it. If it was already an instance of another prefab, it's unlinked from that one first.
    /// </summary>
    public static void Create(Entity source, string reference)
    {
        Unpack(source);
        var node = ToNode(source);
        var ids = new Dictionary<string, string>();
        foreach (var (entity, entityNode) in Pair(source, node))
        {
            var prefabId = Guid.NewGuid();
            ids[entity.Id.ToString()] = prefabId.ToString();
            entityNode["id"] = prefabId.ToString();
            entity.PrefabId = prefabId;
        }
        Remap(node, ids); // references between its objects point at prefab ids in the file
        Write(reference, node);
        source.Add(new PrefabInstance { Prefab = reference });
    }

    /// <summary>Creates a prefab variant whose file stores its changes over the instance's current prefab.</summary>
    public static void CreateVariant(Entity source, string reference)
    {
        if (source.Get<PrefabInstance>() is not { } link || Load(link.Prefab) is not var (baseRoot, _))
            throw new InvalidOperationException("A prefab variant must be made from a prefab instance.");
        var overrides = Overrides(source, baseRoot);
        var root = ToNode(source);
        RemoveComponent(root, nameof(PrefabInstance));
        var path = Path.Combine(ProjectRoot ?? throw new InvalidOperationException("No project is open."), reference.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var file = new JsonObject
        {
            ["format"] = 1,
            ["base"] = link.Prefab,
            ["overrides"] = JsonSerializer.SerializeToNode(overrides, SceneFile.Options),
            ["root"] = root,
        };
        File.WriteAllText(path, file.ToJsonString(SceneFile.Options) + "\n");
        lock (Files) Files.Remove(path);
        // The snapshot stores the original instance IDs as the variant's own IDs.
        foreach (var entity in source.SelfAndDescendants()) entity.PrefabId = entity.Id;
        source.Remove(link);
        source.Add(new PrefabInstance { Prefab = reference });
    }

    /// <summary>A new instance of a prefab (not yet in a scene), or null if it can't be read.</summary>
    public static Entity? Instantiate(string reference)
    {
        if (Load(reference) is not var (root, _)) return null;
        var ids = new Dictionary<string, string>();
        foreach (var node in Walk(root))
        {
            var prefabId = node["id"]!.GetValue<string>();
            node["prefabId"] = prefabId;
            node["id"] = ids[prefabId] = Guid.NewGuid().ToString();
        }
        Remap(root, ids);
        var entity = FromNode(root);
        entity.Add(new PrefabInstance { Prefab = reference });
        return entity;
    }

    /// <summary>Turns an instance back into plain objects, no longer linked to its prefab.</summary>
    public static void Unpack(Entity root)
    {
        if (root.Get<PrefabInstance>() is { } link) root.Remove(link);
        foreach (var entity in root.SelfAndDescendants())
            if (!IsInsideOtherInstance(entity, root)) entity.PrefabId = null;
    }

    static bool IsInsideOtherInstance(Entity entity, Entity root)
    {
        for (var e = entity; e is not null && e != root; e = e.Parent)
            if (e.Get<PrefabInstance>() is not null) return true;
        return false;
    }

    /// <summary>The instance root an entity belongs to (itself, or the nearest ancestor with a <see cref="PrefabInstance"/>).</summary>
    public static Entity? InstanceRootOf(Entity entity)
    {
        for (var e = entity; e is not null; e = e.Parent)
            if (e.Get<PrefabInstance>() is not null) return e;
        return null;
    }

    // ---------------------------------------------------------------- overrides

    /// <summary>
    /// What an instance changes from its prefab: "prefab entity id/path" → the instance's value (null when the
    /// instance doesn't have the field). Components and children the prefab doesn't have aren't listed; they're
    /// kept as the instance's own additions.
    /// </summary>
    public static Dictionary<string, JsonElement?> Overrides(Entity instanceRoot, JsonObject prefabRoot)
    {
        var prefabEntities = Walk(prefabRoot).ToDictionary(n => n["id"]!.GetValue<string>());
        var overrides = new Dictionary<string, JsonElement?>(StringComparer.Ordinal);
        var instanceNode = ToNode(instanceRoot);
        Remap(instanceNode, InstanceToPrefabIds(instanceRoot)); // so references inside the instance compare equal
        foreach (var (entity, node) in Pair(instanceRoot, instanceNode))
        {
            if (entity.PrefabId is not { } id || !prefabEntities.TryGetValue(id.ToString(), out var prefabNode)) continue;
            var mine = Flatten(node);
            var theirs = Flatten(prefabNode);
            var prefabComponents = ComponentKeys(prefabNode);
            foreach (var key in mine.Keys.Union(theirs.Keys))
            {
                if (key.StartsWith("components/", StringComparison.Ordinal) && !prefabComponents.Contains(key.Split('/')[1])) continue;
                mine.TryGetValue(key, out var a);
                theirs.TryGetValue(key, out var b);
                if (a == b) continue;
                overrides[$"{id}/{key}"] = a is null ? null : JsonDocument.Parse(a).RootElement.Clone();
            }
        }
        return overrides;
    }

    /// <summary>Overrides of one instance against its prefab file now; empty if the prefab can't be read.</summary>
    public static Dictionary<string, JsonElement?> CurrentOverrides(Entity instanceRoot) =>
        instanceRoot.Get<PrefabInstance>() is { } link && Load(link.Prefab) is var (root, _) ? Overrides(instanceRoot, root) : [];

    /// <summary>Before saving: stores each instance's overrides in its <see cref="PrefabInstance"/>.</summary>
    public static void RecordOverrides(Scene scene)
    {
        foreach (var root in InstanceRoots(scene))
            if (root.Get<PrefabInstance>() is { } link && Load(link.Prefab) is var (prefab, _))
                link.Overrides = Overrides(root, prefab);
    }

    /// <summary>After loading: rebuilds every instance from its prefab plus its recorded overrides.</summary>
    public static void RefreshAll(Scene scene)
    {
        foreach (var root in InstanceRoots(scene).ToList())
            if (root.Get<PrefabInstance>() is { } link && Load(link.Prefab) is var (prefab, _))
                Replace(scene, root, Rebuild(root, prefab, link.Overrides));
    }

    /// <summary>
    /// Brings an instance up to date with a changed prefab: its overrides are worked out against the prefab
    /// as it was (<paramref name="oldPrefab"/>), then applied to the new one. Returns the replacement root.
    /// </summary>
    public static Entity Refresh(Scene scene, Entity instanceRoot, JsonObject oldPrefab, JsonObject newPrefab) =>
        Replace(scene, instanceRoot, Rebuild(instanceRoot, newPrefab, Overrides(instanceRoot, oldPrefab)));

    /// <summary>Drops an instance's overrides (all, or the ones starting with <paramref name="only"/>), keeping where it's placed.</summary>
    public static Entity? Revert(Scene scene, Entity instanceRoot, string? only = null)
    {
        if (instanceRoot.Get<PrefabInstance>() is not { } link || Load(link.Prefab) is not var (prefab, _)) return null;
        var overrides = Overrides(instanceRoot, prefab);
        var rootId = instanceRoot.PrefabId?.ToString();
        var kept = overrides.Where(o => only is null
                ? o.Key == $"{rootId}/transform/position" || o.Key == $"{rootId}/transform/rotation" // placement stays
                : o.Key != only && !o.Key.StartsWith(only + "/", StringComparison.Ordinal))
            .ToDictionary(o => o.Key, o => o.Value);
        return Replace(scene, instanceRoot, Rebuild(instanceRoot, prefab, kept));
    }

    /// <summary>
    /// Saves an instance's state into its prefab file (all instances then follow), except where the instance
    /// is placed: the prefab keeps its own root position and rotation.
    /// </summary>
    public static void Apply(Entity instanceRoot)
    {
        if (instanceRoot.Get<PrefabInstance>() is not { } link) return;
        var old = Load(link.Prefab)?.Root;
        var node = ToNode(instanceRoot);
        foreach (var (entity, entityNode) in Pair(instanceRoot, node))
        {
            var prefabId = entity.PrefabId ??= Guid.NewGuid(); // the instance's own additions become part of the prefab
            entityNode["id"] = prefabId.ToString();
            entityNode.Remove("prefabId");
        }
        Remap(node, InstanceToPrefabIds(instanceRoot));
        RemoveComponent(node, "PrefabInstance");
        if (old?["transform"] is JsonObject oldTransform && node["transform"] is JsonObject transform)
        {
            transform["position"] = oldTransform["position"]?.DeepClone();
            transform["rotation"] = oldTransform["rotation"]?.DeepClone();
        }
        Write(link.Prefab, node, old);
        link.Overrides = [];
    }

    /// <summary>One change an instance makes to its prefab, for a person to read: which object, which field, this copy's value and the prefab's.</summary>
    public sealed record Change(string Key, string Object, string Field, string Mine, string Prefab, bool Placement);

    /// <summary>
    /// What an instance changes from its prefab, one row per field, in the order the objects and fields come (the root first). <see cref="Change.Placement"/>
    /// marks where the copy itself is put (its root's position and rotation), which Apply never writes into the prefab.
    /// </summary>
    public static IReadOnlyList<Change> Changes(Entity instanceRoot)
    {
        if (instanceRoot.Get<PrefabInstance>() is null || Load(instanceRoot.Get<PrefabInstance>()!.Prefab) is not var (prefab, _)) return [];
        var prefabNodes = Walk(prefab).ToDictionary(n => n["id"]!.GetValue<string>());
        var names = instanceRoot.SelfAndDescendants().Where(e => e.PrefabId is not null).ToDictionary(e => e.PrefabId!.Value.ToString(), e => e.Name);
        var rootId = instanceRoot.PrefabId?.ToString();
        var changes = new List<Change>();
        foreach (var (key, value) in Overrides(instanceRoot, prefab))
        {
            var slash = key.IndexOf('/');
            var (id, field) = (key[..slash], key[(slash + 1)..]);
            var theirs = prefabNodes.TryGetValue(id, out var node) && Flatten(node).TryGetValue(field, out var t) ? t : "(none)";
            var placement = id == rootId && field is "transform/position" or "transform/rotation";
            changes.Add(new Change(key, names.GetValueOrDefault(id, "?"), field, value?.GetRawText() ?? "(none)", theirs, placement));
        }
        return changes;
    }

    /// <summary>
    /// Saves some of an instance's changes into its prefab (keys as <see cref="Changes"/> or <see cref="CurrentOverrides"/> give them): every copy then gets
    /// those, and the rest stay this copy's own.
    /// </summary>
    public static void ApplyOnly(Entity instanceRoot, IEnumerable<string> keys)
    {
        if (instanceRoot.Get<PrefabInstance>() is not { } link || Load(link.Prefab) is not var (prefab, _)) return;
        var chosen = keys.ToHashSet(StringComparer.Ordinal);
        chosen.Remove($"{instanceRoot.PrefabId}/transform/position");
        chosen.Remove($"{instanceRoot.PrefabId}/transform/rotation");
        var overrides = Overrides(instanceRoot, prefab);
        if (!chosen.Overlaps(overrides.Keys)) return;
        var root = (JsonObject)prefab.DeepClone();
        foreach (var node in Walk(root))
        {
            var id = node["id"]!.GetValue<string>();
            foreach (var (key, value) in overrides)
                if (chosen.Contains(key) && key.StartsWith(id + "/", StringComparison.Ordinal)) Set(node, key[(id.Length + 1)..], value);
        }
        Write(link.Prefab, root, prefab);
        link.Overrides = overrides.Where(o => !chosen.Contains(o.Key)).ToDictionary(o => o.Key, o => o.Value);
    }

    public static Entity? RevertSelected(Scene scene, Entity instanceRoot, IEnumerable<string> keys)
    {
        if (instanceRoot.Get<PrefabInstance>() is not { } link || Load(link.Prefab) is not var (prefab, _)) return null;
        var keep = Overrides(instanceRoot, prefab);
        var changed = false;
        foreach (var key in keys) changed |= keep.Remove(key);
        return changed ? Replace(scene, instanceRoot, Rebuild(instanceRoot, prefab, keep)) : instanceRoot;
    }

    // ---------------------------------------------------------------- rebuilding

    static Entity Rebuild(Entity instanceRoot, JsonObject prefabRoot, IReadOnlyDictionary<string, JsonElement?> overrides)
    {
        var instanceNodes = Pair(instanceRoot, ToNode(instanceRoot)).ToList();
        var byPrefabId = instanceNodes.Where(p => p.Entity.PrefabId is not null).ToDictionary(p => p.Entity.PrefabId!.Value.ToString());
        var root = (JsonObject)prefabRoot.DeepClone();

        // Overrides are in the prefab's id space; then every id moves to the instance's (kept where the
        // instance has the object, so references to it and the selection survive).
        var ids = new Dictionary<string, string>();
        foreach (var node in Walk(root))
        {
            var prefabId = node["id"]!.GetValue<string>();
            foreach (var (key, value) in overrides)
                if (key.StartsWith(prefabId + "/", StringComparison.Ordinal)) Set(node, key[(prefabId.Length + 1)..], value);
            ids[prefabId] = byPrefabId.TryGetValue(prefabId, out var existing) ? existing.Entity.Id.ToString() : Guid.NewGuid().ToString();
        }
        Remap(root, ids);

        foreach (var node in Walk(root).ToList())
        {
            var prefabId = node["id"]!.GetValue<string>();
            node["prefabId"] = prefabId;
            node["id"] = ids[prefabId];
            byPrefabId.TryGetValue(prefabId, out var mine);

            if (mine.Node is null) continue;
            // The instance's own additions: components and children the prefab doesn't have.
            var prefabComponents = ComponentKeys(node);
            var components = (JsonArray)(node["components"] ??= new JsonArray());
            foreach (var (key, component) in Slots(mine.Node["components"]))
                if (!prefabComponents.Contains(key) && key != "PrefabInstance")
                    components.Add(component.DeepClone());
            var children = (JsonArray)(node["children"] ??= new JsonArray());
            foreach (var child in mine.Entity.Children.Where(c => c.PrefabId is null))
                children.Add(ToNode(child));
        }

        var rebuilt = FromNode(root);
        if (instanceRoot.Get<PrefabInstance>() is { } link)
            rebuilt.Add(new PrefabInstance { Prefab = link.Prefab, Overrides = new(overrides) });
        return rebuilt;
    }

    static Entity Replace(Scene scene, Entity old, Entity replacement)
    {
        if (old.Scene != scene) return replacement;
        var (parent, index) = scene.Detach(old);
        scene.Attach(replacement, parent, index);
        ComponentConverter.ResolveEntityReferences(scene);
        return replacement;
    }

    static IEnumerable<Entity> InstanceRoots(Scene scene) => scene.All().Where(e => e.Get<PrefabInstance>() is not null);

    // ---------------------------------------------------------------- JSON helpers

    static Dictionary<string, string> InstanceToPrefabIds(Entity instanceRoot) =>
        instanceRoot.SelfAndDescendants().Where(e => e.PrefabId is not null).ToDictionary(e => e.Id.ToString(), e => e.PrefabId!.Value.ToString());

    /// <summary>Rewrites entity references (id strings in fields) by <paramref name="ids"/>; ids and prefab ids themselves are left alone.</summary>
    static void Remap(JsonNode? node, IReadOnlyDictionary<string, string> ids)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var (key, value) in obj.ToList())
                {
                    if (key is "id" or "prefabId") continue;
                    if (value is JsonValue v && v.TryGetValue<string>(out var text) && ids.TryGetValue(text, out var mapped)) obj[key] = mapped;
                    else Remap(value, ids);
                }
                break;
            case JsonArray array:
                for (var i = 0; i < array.Count; i++)
                {
                    if (array[i] is JsonValue v && v.TryGetValue<string>(out var text) && ids.TryGetValue(text, out var mapped)) array[i] = mapped;
                    else Remap(array[i], ids);
                }
                break;
        }
    }

    static JsonObject ToNode(Entity entity) => (JsonObject)JsonSerializer.SerializeToNode(entity, SceneFile.Options)!;

    static Entity FromNode(JsonObject node)
    {
        var entity = node.Deserialize<Entity>(SceneFile.Options)!;
        Relink(entity);
        return entity;

        static void Relink(Entity e)
        {
            e.Transform.Owner = e;
            foreach (var component in e.Components) component.Entity = e;
            foreach (var child in e.Children)
            {
                child.Parent = e;
                Relink(child);
            }
        }
    }

    /// <summary>Each entity in a tree with its JSON node (the node was made from the entity, so they line up).</summary>
    static IEnumerable<(Entity Entity, JsonObject Node)> Pair(Entity entity, JsonObject node)
    {
        yield return (entity, node);
        var children = node["children"] as JsonArray ?? [];
        for (var i = 0; i < entity.Children.Count && i < children.Count; i++)
            foreach (var pair in Pair(entity.Children[i], (JsonObject)children[i]!))
                yield return pair;
    }

    static IEnumerable<JsonObject> Walk(JsonObject node)
    {
        yield return node;
        foreach (var child in (node["children"] as JsonArray ?? []).OfType<JsonObject>())
            foreach (var descendant in Walk(child))
                yield return descendant;
    }

    static string ComponentKey(JsonObject component) =>
        component["type"]?.GetValue<string>() is "Script" ? $"Script:{component["script"]?.GetValue<string>()}" : Canonical(component["type"]?.GetValue<string>() ?? "");

    /// <summary>Older component names for today's (colliders were one component per shape), so old files and overrides still match.</summary>
    static string Canonical(string type) => type is "BoxCollider" or "SphereCollider" or "CapsuleCollider" ? nameof(Collider) : type;

    static HashSet<string> ComponentKeys(JsonObject entity) =>
        [.. Slots(entity["components"]).Select(slot => slot.Key)];

    // Keep existing paths for the first component, and identify siblings in list order.
    static IEnumerable<(string Key, JsonObject Node)> Slots(JsonNode? components)
    {
        var counts = new Dictionary<string, int>();
        foreach (var component in (components as JsonArray ?? []).OfType<JsonObject>())
        {
            var key = ComponentKey(component);
            var index = counts.GetValueOrDefault(key);
            counts[key] = index + 1;
            yield return (index == 0 ? key : $"{key}#{index + 1}", component);
        }
    }

    static void RemoveComponent(JsonObject entity, string key)
    {
        if (entity["components"] is not JsonArray components) return;
        foreach (var component in components.OfType<JsonObject>().Where(c => ComponentKey(c) == key).ToList()) components.Remove(component);
    }

    /// <summary>
    /// An entity's fields as "path" → JSON text: name, active, transform/position..., and
    /// components/Key/field (script fields under components/Script:Name/fields/x, shader settings under
    /// components/MeshRenderer/properties/Color). Vectors and lists are single fields.
    /// </summary>
    static Dictionary<string, string> Flatten(JsonObject entity)
    {
        var flat = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in entity)
        {
            switch (key)
            {
                case "id" or "children" or "prefabId": break;
                case "components":
                    foreach (var (componentKey, component) in Slots(value))
                    {
                        if (componentKey == "PrefabInstance") continue;
                        foreach (var (field, fieldValue) in component)
                            if (field is not ("type" or "script")) Leaves($"components/{componentKey}/{field}", fieldValue, flat);
                    }
                    break;
                default:
                    Leaves(key, value, flat);
                    break;
            }
        }
        return flat;
    }

    static void Leaves(string path, JsonNode? value, Dictionary<string, string> into)
    {
        if (value is JsonObject obj && !IsVector(obj))
        {
            foreach (var (key, child) in obj) Leaves($"{path}/{key}", child, into);
            return;
        }
        into[path] = value?.ToJsonString() ?? "null";
    }

    static bool IsVector(JsonObject obj) => obj.Count is > 0 and <= 4 && obj.All(p => p.Key is "x" or "y" or "z" or "w");

    /// <summary>Sets (or with null, removes) a flattened path in an entity node.</summary>
    static void Set(JsonObject entity, string path, JsonElement? value)
    {
        var parts = path.Split('/');
        JsonObject? target = entity;
        var i = 0;
        if (parts[0] == "components" && parts.Length >= 3)
        {
            var components = (JsonArray)(entity["components"] ??= new JsonArray());
            target = Slots(components).FirstOrDefault(slot => slot.Key == Canonical(parts[1])).Node;
            if (target is null) return; // the prefab no longer has this component: nothing to override
            i = 2;
        }
        for (; i < parts.Length - 1; i++)
        {
            if (target[parts[i]] is not JsonObject next)
            {
                if (value is null) return;
                target[parts[i]] = next = new JsonObject();
            }
            target = next;
        }
        if (value is null) target.Remove(parts[^1]);
        else target[parts[^1]] = JsonNode.Parse(value.Value.GetRawText());
    }
}
