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
public static partial class Prefabs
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
        var path = Path.Combine(root, reference.Replace('/', Path.DirectorySeparatorChar));
        if (chain.Count >= 128 || !chain.Add(Path.GetFullPath(path))) return null;
        try { return Load(reference, path, chain); }
        finally { chain.Remove(Path.GetFullPath(path)); } // (two copies of one prefab side by side are no loop)
    }

    static (JsonObject Root, int Version)? Load(string reference, string path, HashSet<string> chain)
    {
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
                    entity = Rebuild(entity, baseRoot, ReadOverrides(file["overrides"]), SameEachTime(entity));
                }
                var follows = ResolveInner(entity, chain) || isVariant;
                // What follows other prefabs is looked at again after the cache window: its own timestamp doesn't change when theirs do.
                var version = cached is not null && JsonNode.DeepEquals(cached.Root, entity) ? cached.Version : ++_versions;
                Files[path] = new Cached(entity, follows ? DateTime.MinValue : written, now, version);
                return ((JsonObject)entity.DeepClone(), version);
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
        Names.Clear();
        lock (Files)
        {
            Forget(path);
        }
    }

    /// <summary>Reads a prefab again the next time it is asked for, and the ones that follow it too (variants, and prefabs with copies of it inside).</summary>
    static void Forget(string path)
    {
        RootIds.Remove(path);
        var stale = Environment.TickCount64 - 1000;
        foreach (var (key, cached) in Files.ToArray())
            if (key == path || cached.Written == DateTime.MinValue) Files[key] = cached with { Written = DateTime.MinValue, CheckedAt = stale };
    }

    /// <summary>A prefab's path by its name ("Enemy" → "Assets/Prefabs/Enemy.prefab"), searching Assets/; null if none.</summary>
    public static string? FindByName(string name)
    {
        if (ProjectRoot is not { } root || !Directory.Exists(Path.Combine(root, "Assets"))) return null;
        return KnownByName(root, name) ?? Search(root, name);
    }

    static string? Search(string root, string name)
    {
        var file = Directory.EnumerateFiles(Path.Combine(root, "Assets"), name + Extension, SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal).FirstOrDefault();
        if (file is null) { Names.TryRemove((root, name), out _); return null; }
        var reference = Path.GetRelativePath(root, file).Replace('\\', '/');
        Names[(root, name)] = (reference, Environment.TickCount64);
        return reference;
    }

    // ---------------------------------------------------------------- making and placing

    /// <summary>
    /// Saves <paramref name="source"/> (and its children) as a new prefab file and turns it into an instance
    /// of it. If it was already an instance of another prefab, it's unlinked from that one first.
    /// </summary>
    public static void Create(Entity source, string reference)
    {
        Unpack(source);
        Write(reference, ToFile(source, new Dictionary<string, string>()));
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
        RecordInner(root);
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
        lock (Files) Forget(path);
        // The snapshot stores the original instance IDs as the variant's own IDs.
        foreach (var entity in source.SelfAndDescendants()) entity.PrefabId = entity.Id;
        source.Remove(link);
        source.Add(new PrefabInstance { Prefab = reference });
    }

    /// <summary>A new instance of a prefab (not yet in a scene), or null if it can't be read.</summary>
    public static Entity? Instantiate(string reference) => Instantiate(reference, null);

    /// <summary>The same, giving the copy's objects these ids (the prefab's id → the copy's); objects that have none are left out.</summary>
    internal static Entity? Instantiate(string reference, IReadOnlyDictionary<string, string>? known) => (known is null ? FromStock(reference) : null) ?? Make(reference, known);

    static Entity? Make(string reference, IReadOnlyDictionary<string, string>? known)
    {
        if (Load(reference) is not var (root, _)) return null;
        var ids = new Dictionary<string, string>();
        foreach (var node in Walk(root))
        {
            var prefabId = node["id"]!.GetValue<string>();
            node["prefabId"] = prefabId;
            node["id"] = ids[prefabId] = known?.GetValueOrDefault(prefabId) ?? Guid.NewGuid().ToString();
        }
        Remap(root, ids);
        var entity = FromNode(root);
        entity.Add(new PrefabInstance { Prefab = reference });
        if (known is not null) foreach (var part in entity.SelfAndDescendants().ToList()) part.Children.RemoveAll(c => c.PrefabId is { } id && !known.ContainsKey(id.ToString()));
        return entity;
    }

    /// <summary>Turns an instance back into plain objects, no longer linked to its prefab. Copies of other prefabs inside it become copies of their own.</summary>
    public static void Unpack(Entity root)
    {
        var link = root.Get<PrefabInstance>();
        Loosen(root, link?.Prefab);
        if (link is not null) root.Remove(link);
    }

    /// <summary>
    /// Makes objects that were part of a copy of <paramref name="reference"/> objects of their own (they were taken out of it, or are duplicates):
    /// copies of other prefabs among them follow those directly from now on.
    /// </summary>
    public static void Loosen(Entity part, string? reference)
    {
        var inner = reference is null ? [] : InnerIds(reference);
        foreach (var entity in Own(part).ToList())
            entity.PrefabId = entity.PrefabId is { } id && inner.TryGetValue(id.ToString(), out var own) ? Guid.Parse(own) : null;
    }

    /// <summary>
    /// The root of the copy an entity belongs to: itself or an ancestor, or null for a plain object. A copy that came inside another prefab's copy
    /// belongs to the outer one; a copy put there since is its own.
    /// </summary>
    public static Entity? InstanceRootOf(Entity entity)
    {
        for (var e = entity; e is not null; e = e.Parent)
            if (IsOwnCopy(e)) return e;
        return null;
    }

    // ---------------------------------------------------------------- copies inside copies

    // A copy inside a prefab has two sets of ids. In the prefab's file, "id" is the object's id in that file and "prefabId" its id in the prefab it is
    // a copy of. In a scene, an object's PrefabId is always its id in the outermost prefab it came with. So an object with a PrefabInstance is a copy of its own
    // exactly when its PrefabId is the root of the prefab it names.

    static readonly Dictionary<string, (string? Id, DateTime Written, long CheckedAt)> RootIds = new(StringComparer.Ordinal); // by full path

    /// <summary>The id of a prefab's root object, without reading what is inside it; null if there's no such prefab.</summary>
    static string? RootIdOf(string reference)
    {
        if (ProjectRoot is not { } root || reference.Length == 0) return null;
        var path = Path.Combine(root, reference.Replace('/', Path.DirectorySeparatorChar));
        lock (Files)
        {
            var now = Environment.TickCount64;
            if (RootIds.TryGetValue(path, out var known) && now - known.CheckedAt < 500) return known.Id;
            string? id = null;
            var written = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : default;
            if (written != default && written == known.Written) id = known.Id;
            else if (written != default)
            {
                try { id = JsonNode.Parse(File.ReadAllText(path))?["root"]?["id"]?.GetValue<string>(); }
                catch (Exception e) when (e is JsonException or IOException or InvalidOperationException) { }
            }
            RootIds[path] = (id, written, now);
            return id;
        }
    }

    /// <summary>Whether this object is the root of a copy that follows its prefab by itself (see <see cref="InstanceRootOf"/>). One whose prefab is missing counts.</summary>
    public static bool IsOwnCopy(Entity entity) =>
        entity.Get<PrefabInstance>() is { } link && (RootIdOf(link.Prefab) is not { } root || string.Equals(entity.PrefabId?.ToString(), root, StringComparison.OrdinalIgnoreCase));

    static bool IsOwnCopy(JsonObject node) =>
        LinkOf(node)?["prefab"]?.GetValue<string>() is { } prefab && (RootIdOf(prefab) is not { } root || string.Equals(PrefabIdOf(node), root, StringComparison.OrdinalIgnoreCase));

    static JsonObject? LinkOf(JsonObject node) =>
        (node["components"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(c => c["type"]?.GetValue<string>() == nameof(PrefabInstance));

    static string IdOf(JsonObject node) => node["id"]!.GetValue<string>();
    static string? PrefabIdOf(JsonObject node) => node["prefabId"]?.GetValue<string>();

    /// <summary>A copy's own objects: without the copies of other prefabs that were put under it since.</summary>
    static IEnumerable<Entity> Own(Entity root)
    {
        yield return root;
        foreach (var child in root.Children)
            if (!IsOwnCopy(child))
                foreach (var e in Own(child)) yield return e;
    }

    static IEnumerable<JsonObject> Own(JsonObject root)
    {
        yield return root;
        foreach (var child in (root["children"] as JsonArray ?? []).OfType<JsonObject>())
            if (!IsOwnCopy(child))
                foreach (var node in Own(child)) yield return node;
    }

    /// <summary>The prefab a variant follows, or null for a prefab that isn't one.</summary>
    public static string? BaseOf(string reference)
    {
        try { return ReadText(reference) is { } text && JsonNode.Parse(text)?["base"]?.GetValue<string>() is { Length: > 0 } parent ? parent : null; }
        catch (JsonException) { return null; }
    }

    /// <summary>For each object of a prefab that is inside a copy of another: its id in this prefab → its id in that one.</summary>
    static Dictionary<string, string> InnerIds(string reference)
    {
        var inner = new Dictionary<string, string>();
        if (Load(reference) is not var (root, _)) return inner;
        var fromBase = BaseOf(reference) is { } parent && parent != reference ? InnerIds(parent) : [];
        Look(root, false);
        return inner;

        void Look(JsonObject node, bool inside)
        {
            inside |= node != root && IsOwnCopy(node);
            if (PrefabIdOf(node) is { } id)
            {
                if (inside) inner[IdOf(node)] = id;
                else if (fromBase.TryGetValue(id, out var deeper)) inner[IdOf(node)] = deeper; // a variant's objects name the base's
            }
            foreach (var child in (node["children"] as JsonArray ?? []).OfType<JsonObject>()) Look(child, inside);
        }
    }

    /// <summary>Brings the copies of other prefabs inside a prefab up to date with theirs. False when there are none.</summary>
    static bool ResolveInner(JsonObject node, HashSet<string> chain)
    {
        var any = false;
        if (node["children"] is not JsonArray children) return false;
        for (var i = 0; i < children.Count; i++)
        {
            if (children[i] is not JsonObject child) continue;
            if (IsOwnCopy(child))
            {
                any = true;
                var link = LinkOf(child)!;
                if (Load(link["prefab"]!.GetValue<string>(), chain) is var (prefab, _))
                    children[i] = child = Rebuild(child, prefab, ReadOverrides(link["overrides"]), SameEachTime(child));
            }
            any |= ResolveInner(child, chain);
        }
        return any;
    }

    /// <summary>Before a prefab is written: notes what each copy inside it changes from its own prefab, so changes to that one reach it.</summary>
    static void RecordInner(JsonObject node)
    {
        foreach (var child in (node["children"] as JsonArray ?? []).OfType<JsonObject>())
        {
            if (IsOwnCopy(child) && LinkOf(child) is { } link && Load(link["prefab"]!.GetValue<string>()) is var (prefab, _))
                link["overrides"] = JsonSerializer.SerializeToNode(Overrides(child, prefab), SceneFile.Options);
            RecordInner(child);
        }
    }

    static Dictionary<string, JsonElement?> ReadOverrides(JsonNode? node) => node?.Deserialize<Dictionary<string, JsonElement?>>(SceneFile.Options) ?? [];

    /// <summary>Ids for objects a prefab gained since a copy of it was saved: the same ones each time that copy is read, so changes to them can be kept.</summary>
    static Func<string, string> SameEachTime(JsonObject copy)
    {
        var id = IdOf(copy);
        return prefabId => new Guid(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{id}/{prefabId}")).AsSpan(0, 16)).ToString();
    }

    /// <summary>Whether a prefab is <paramref name="other"/> or has a copy of it inside, at any depth.</summary>
    public static bool Contains(string reference, string other)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return Look(reference);
        bool Look(string prefab)
        {
            if (prefab == other) return true;
            if (!seen.Add(prefab) || ProjectRoot is not { } root) return false;
            try
            {
                var file = JsonNode.Parse(File.ReadAllText(Path.Combine(root, prefab.Replace('/', Path.DirectorySeparatorChar))));
                if (file?["base"]?.GetValue<string>() is { Length: > 0 } parent && Look(parent)) return true;
                return file?["root"] is JsonObject node && Walk(node).Any(n => LinkOf(n)?["prefab"]?.GetValue<string>() is { } inside && Look(inside));
            }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return false; }
        }
    }

    /// <summary>
    /// A tree of objects as a prefab file has it, their PrefabIds now naming it. <paramref name="inner"/> is <see cref="InnerIds"/> of the prefab they are a copy of already.
    /// </summary>
    static JsonObject ToFile(Entity root, IReadOnlyDictionary<string, string> inner)
    {
        var node = ToNode(root);
        var own = Own(root).ToHashSet();
        var ids = new Dictionary<string, string>();
        var used = new HashSet<Guid>();
        foreach (var (entity, entityNode) in Pair(root, node))
        {
            // Additions become part of the prefab. In a copy of another prefab put here since, PrefabId is the id in that one, and is kept beside the new one.
            var before = entity.PrefabId;
            var id = own.Contains(entity) && before is { } known && used.Add(known) ? known : Guid.NewGuid();
            var innerId = !own.Contains(entity) ? before?.ToString() : before is null ? null : inner.GetValueOrDefault(before.Value.ToString());
            entity.PrefabId = id;
            ids[entity.Id.ToString()] = id.ToString();
            entityNode["id"] = id.ToString();
            if (innerId is null) entityNode.Remove("prefabId");
            else entityNode["prefabId"] = innerId;
        }
        Remap(node, ids); // references between its objects point at prefab ids in the file
        RemoveComponent(node, nameof(PrefabInstance));
        RecordInner(node);
        return node;
    }

    // ---------------------------------------------------------------- overrides

    /// <summary>
    /// What an instance changes from its prefab: "prefab entity id/path" → the instance's value (null when the
    /// instance doesn't have the field). Components and children the prefab doesn't have aren't listed; they're
    /// kept as the instance's own additions.
    /// </summary>
    public static Dictionary<string, JsonElement?> Overrides(Entity instanceRoot, JsonObject prefabRoot)
    {
        // (an unsaved script reference is only written for an object that is in the scene, so this starts from the object, not a copy of it)
        return Overrides(ToNode(instanceRoot), prefabRoot);
    }

    static Dictionary<string, JsonElement?> Overrides(JsonObject copy, JsonObject prefabRoot)
    {
        var prefabNodes = Walk(prefabRoot).ToDictionary(IdOf);
        var overrides = new Dictionary<string, JsonElement?>(StringComparer.Ordinal);
        copy = (JsonObject)copy.DeepClone();
        var own = Own(copy).ToList();
        Remap(copy, CopyToPrefabIds(own)); // so references inside the copy compare equal
        var seen = new HashSet<string>();
        foreach (var node in own)
        {
            if (PrefabIdOf(node) is not { } id || !seen.Add(id) || !prefabNodes.TryGetValue(id, out var prefabNode)) continue;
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
        foreach (var root in scene.Roots.ToList()) Refreshed(root);
        ComponentReferences.Repair(scene);

        void Refreshed(Entity entity)
        {
            // Rebuilding makes every object below anew, copies put under this one included: go on with the new ones.
            if (IsOwnCopy(entity) && entity.Get<PrefabInstance>() is { } link && Load(link.Prefab) is var (prefab, _))
                entity = Replace(scene, entity, Rebuild(entity, prefab, link.Overrides));
            foreach (var child in entity.Children.ToList()) Refreshed(child);
        }
    }

    /// <summary>
    /// Brings an instance up to date with a changed prefab: its overrides are worked out against the prefab
    /// as it was (<paramref name="oldPrefab"/>), then applied to the new one. Its objects stay the same ones, so the selection and undo history still hold them.
    /// </summary>
    public static Entity Refresh(Scene scene, Entity instanceRoot, JsonObject oldPrefab, JsonObject newPrefab) =>
        Adopt(scene, instanceRoot, Rebuild(instanceRoot, newPrefab, Overrides(instanceRoot, oldPrefab)));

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
        return Adopt(scene, instanceRoot, Rebuild(instanceRoot, prefab, kept));
    }

    /// <summary>
    /// Saves an instance's state into its prefab file (all instances then follow), except where the instance
    /// is placed: the prefab keeps its own root position and rotation.
    /// </summary>
    public static void Apply(Entity instanceRoot)
    {
        if (instanceRoot.Get<PrefabInstance>() is not { } link) return;
        RefuseLoop(link.Prefab, instanceRoot.SelfAndDescendants().Skip(1));
        var old = Load(link.Prefab)?.Root;
        var node = ToFile(instanceRoot, InnerIds(link.Prefab));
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
        var names = Own(instanceRoot).Where(e => e.PrefabId is not null).DistinctBy(e => e.PrefabId).ToDictionary(e => e.PrefabId!.Value.ToString(), e => e.Name);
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
        RecordInner(root);
        Write(link.Prefab, root, prefab);
        link.Overrides = overrides.Where(o => !chosen.Contains(o.Key)).ToDictionary(o => o.Key, o => o.Value);
    }

    public static Entity? RevertSelected(Scene scene, Entity instanceRoot, IEnumerable<string> keys)
    {
        if (instanceRoot.Get<PrefabInstance>() is not { } link || Load(link.Prefab) is not var (prefab, _)) return null;
        var keep = Overrides(instanceRoot, prefab);
        var changed = false;
        foreach (var key in keys) changed |= keep.Remove(key);
        return changed ? Adopt(scene, instanceRoot, Rebuild(instanceRoot, prefab, keep)) : instanceRoot;
    }

    // ---------------------------------------------------------------- rebuilding

    static Entity Rebuild(Entity instanceRoot, JsonObject prefabRoot, IReadOnlyDictionary<string, JsonElement?> overrides) =>
        FromNode(Rebuild(ToNode(instanceRoot), prefabRoot, overrides, _ => Guid.NewGuid().ToString()));

    /// <param name="newId">The id for an object the copy doesn't have yet, by its id in the prefab.</param>
    static JsonObject Rebuild(JsonObject copy, JsonObject prefabRoot, IReadOnlyDictionary<string, JsonElement?> overrides, Func<string, string> newId)
    {
        var byPrefabId = new Dictionary<string, JsonObject>();
        foreach (var node in Own(copy))
            if (PrefabIdOf(node) is { } id) byPrefabId.TryAdd(id, node);
        var root = (JsonObject)prefabRoot.DeepClone();

        // Overrides are in the prefab's id space; then every id moves to the instance's (kept where the
        // instance has the object, so references to it and the selection survive).
        var ids = new Dictionary<string, string>();
        foreach (var node in Walk(root))
        {
            var prefabId = IdOf(node);
            foreach (var (key, value) in overrides)
                if (key.StartsWith(prefabId + "/", StringComparison.Ordinal)) Set(node, key[(prefabId.Length + 1)..], value);
            ids[prefabId] = byPrefabId.TryGetValue(prefabId, out var existing) ? IdOf(existing) : newId(prefabId);
        }
        Remap(root, ids);

        foreach (var node in Walk(root).ToList())
        {
            var prefabId = IdOf(node);
            node["prefabId"] = prefabId;
            node["id"] = ids[prefabId];
            if (!byPrefabId.TryGetValue(prefabId, out var mine)) continue;
            // The instance's own additions: components and children the prefab doesn't have (copies of other prefabs put there among them).
            var prefabComponents = ComponentKeys(node);
            var components = (JsonArray)(node["components"] ??= new JsonArray());
            foreach (var (key, component) in Slots(mine["components"]))
                if (!prefabComponents.Contains(key) && key != nameof(PrefabInstance))
                    components.Add(component.DeepClone());
            var children = (JsonArray)(node["children"] ??= new JsonArray());
            foreach (var child in (mine["children"] as JsonArray ?? []).OfType<JsonObject>())
                if (PrefabIdOf(child) is null || IsOwnCopy(child)) children.Add(child.DeepClone());
        }

        if (LinkOf(copy)?["prefab"]?.GetValue<string>() is { } reference)
            ((JsonArray)(root["components"] ??= new JsonArray())).Add(
                JsonSerializer.SerializeToNode<Component>(new PrefabInstance { Prefab = reference, Overrides = new(overrides) }, SceneFile.Options));
        return root;
    }

    static Entity Replace(Scene scene, Entity old, Entity replacement)
    {
        if (old.Scene != scene) return replacement;
        var (parent, index) = scene.Detach(old);
        scene.Attach(replacement, parent, index);
        ComponentConverter.ResolveEntityReferences(scene);
        return replacement;
    }

    static IEnumerable<Entity> InstanceRoots(Scene scene) => scene.All().Where(IsOwnCopy);

    // ---------------------------------------------------------------- JSON helpers

    static Dictionary<string, string> CopyToPrefabIds(IEnumerable<JsonObject> own) =>
        own.Where(n => PrefabIdOf(n) is not null).ToDictionary(IdOf, n => PrefabIdOf(n)!);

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

    internal static JsonObject ToNode(Entity entity) => (JsonObject)JsonSerializer.SerializeToNode(entity, SceneFile.Options)!;

    internal static Entity FromNode(JsonObject node)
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
