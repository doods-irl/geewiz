using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>What the editor needs of prefabs: changing copies in place, snapshots for undo, keeping a scene's copies up to date, and editing a prefab by itself.</summary>
public static partial class Prefabs
{
    // ---------------------------------------------------------------- in place

    /// <summary>
    /// Gives <paramref name="old"/> (in the scene) everything <paramref name="fresh"/> has. Objects with the same id, and components of the same kind on them,
    /// stay the objects they were, so the selection, undo history and scripts that point at them go on working.
    /// </summary>
    /// <param name="known">Objects taken out earlier that may come back (undoing); found by id.</param>
    static Entity Adopt(Scene scene, Entity old, Entity fresh, IEnumerable<Entity>? known = null)
    {
        if (old.Scene != scene) return fresh;
        var byId = new Dictionary<Guid, Entity>();
        foreach (var entity in old.SelfAndDescendants().Concat(known ?? [])) byId.TryAdd(entity.Id, entity);
        var pairs = new List<(Component Old, Component Fresh)>();

        var (parent, index) = scene.Detach(old);
        var result = Take(fresh);
        scene.Attach(result, parent, index);
        ComponentConverter.ResolveEntityReferences(scene);
        foreach (var (component, wanted) in pairs)
        {
            wanted.Entity = component.Entity;
            var text = Text(wanted);
            if (Text(component) == text) continue;
            CopyValues(wanted, component);
            if (Text(component) == text) { wanted.Entity = null; continue; }
            wanted.Entity = null;
            wanted.CopiedFrom(component);
            component.Entity!.Replace(component, wanted); // it keeps something that can't be set from outside: the new one takes its place
        }
        ComponentReferences.Repair(scene);
        return result;

        Entity Take(Entity from)
        {
            var children = from.Children.ToList();
            if (!byId.TryGetValue(from.Id, out var to)) to = from;
            else
            {
                (to.Name, to.Active, to.Layer, to.SavedTags, to.Row, to.PrefabId) = (from.Name, from.Active, from.Layer, from.SavedTags, from.Row, from.PrefabId);
                (to.Transform.Position, to.Transform.Rotation, to.Transform.Scale) = (from.Transform.Position, from.Transform.Rotation, from.Transform.Scale);
                var had = to.Components.ToList();
                to.Components.Clear();
                foreach (var component in from.Components)
                {
                    var same = had.FirstOrDefault(c => c.GetType() == component.GetType() && (c as MissingScript)?.ScriptName == (component as MissingScript)?.ScriptName);
                    if (same is not null)
                    {
                        had.Remove(same);
                        pairs.Add((same, component));
                    }
                    to.Components.Add(same ?? component);
                }
                foreach (var gone in had) gone.Entity = null;
            }
            var kept = children.Select(Take).ToList();
            foreach (var child in to.Children) child.Parent = null;
            to.Children.Clear();
            to.Children.AddRange(kept);
            return to;
        }

        static string Text(Component component) => JsonSerializer.Serialize(component, SceneFile.Options);
    }

    static readonly ConditionalWeakTable<Type, PropertyInfo[]> Saved = new();

    /// <summary>Sets everything a component saves, through its own properties as the Inspector does.</summary>
    static void CopyValues(Component from, Component to)
    {
        foreach (var property in Saved.GetValue(from.GetType(), static type =>
                 [.. type.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Where(IsSaved)]))
            property.SetValue(to, property.GetValue(from));
        if (from is Script)
            foreach (var field in ScriptTypes.Fields(from.GetType())) field.SetValue(to, field.GetValue(from));

        static bool IsSaved(PropertyInfo property)
        {
            if (!property.CanRead || !property.CanWrite || property.GetIndexParameters().Length > 0) return false;
            if (property.GetCustomAttribute<JsonIgnoreAttribute>() is { Condition: JsonIgnoreCondition.Always }) return false;
            return property is { GetMethod.IsPublic: true, SetMethod.IsPublic: true } || property.IsDefined(typeof(JsonIncludeAttribute));
        }
    }

    // ---------------------------------------------------------------- undo

    /// <summary>An object and everything under it as it was, to put back with <see cref="Restore"/>.</summary>
    public sealed class Snapshot
    {
        internal Snapshot(Entity root) => (Node, Objects) = (ToNode(root), [.. root.SelfAndDescendants()]);
        internal JsonObject Node { get; }
        internal List<Entity> Objects { get; }
    }

    public static Snapshot Remember(Entity root) => new(root);

    /// <summary>Puts an object back as it was, in place: it and what is under it are the same objects as then.</summary>
    public static void Restore(Scene scene, Entity root, Snapshot snapshot) => Adopt(scene, root, FromNode((JsonObject)snapshot.Node.DeepClone()), snapshot.Objects);

    /// <summary>A prefab file's text, or null when it can't be read.</summary>
    public static string? ReadText(string reference)
    {
        if (ProjectRoot is not { } root) return null;
        try { return File.ReadAllText(Path.Combine(root, reference.Replace('/', Path.DirectorySeparatorChar))); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Writes a prefab file's text back (undoing and redoing Apply).</summary>
    public static void WriteText(string reference, string text)
    {
        var path = Path.Combine(ProjectRoot ?? throw new InvalidOperationException("No project is open."), reference.Replace('/', Path.DirectorySeparatorChar));
        File.WriteAllText(path + ".tmp", text);
        File.Move(path + ".tmp", path, overwrite: true);
        lock (Files) Forget(path);
    }

    // ---------------------------------------------------------------- keeping a scene's copies up to date

    static readonly ConditionalWeakTable<Scene, Dictionary<string, (JsonObject Root, int Version)>> Followed = new();

    /// <summary>
    /// Brings every copy in the scene up to date with prefabs that changed since this was last called for that scene, keeping each copy's own changes.
    /// Returns how many copies of which prefabs changed.
    /// </summary>
    /// <param name="except">A copy that is as it should be already.</param>
    public static IReadOnlyList<(string Prefab, int Copies)> UpdateCopies(Scene scene, Entity? except = null)
    {
        var seen = Followed.GetOrCreateValue(scene);
        List<(string, int)>? updated = null;
        foreach (var group in InstanceRoots(scene).GroupBy(e => e.Get<PrefabInstance>()!.Prefab).ToList())
        {
            if (Load(group.Key) is not var (root, version)) continue;
            var known = seen.TryGetValue(group.Key, out var before);
            if (known && before.Version == version) continue;
            seen[group.Key] = (root, version);
            if (!known || JsonNode.DeepEquals(before.Root, root)) continue;
            var count = 0;
            foreach (var copy in group)
            {
                if (copy.Scene != scene || copy == except) continue;
                Refresh(scene, copy, before.Root, root);
                count++;
            }
            if (count > 0) (updated ??= []).Add((group.Key, count));
        }
        return updated ?? [];
    }

    // ---------------------------------------------------------------- editing a prefab by itself

    /// <summary>A prefab's own objects (not a copy), to edit and give back to <see cref="Save"/>. Null when it can't be read.</summary>
    public static Entity? Open(string reference) => Load(reference) is var (root, _) ? FromNode(root) : null;

    /// <summary>The same from a file's text that isn't saved (crash recovery); it has to be a plain prefab or variant file as <see cref="ToText"/> gives.</summary>
    public static Entity OpenText(string text) =>
        FromNode(JsonNode.Parse(text)?["root"] as JsonObject ?? throw new JsonException("No \"root\" entity."));

    /// <summary>What <see cref="Open"/> gave, as text for <see cref="OpenText"/>.</summary>
    public static string ToText(Entity root) => new JsonObject { ["format"] = 1, ["root"] = ToNode(root) }.ToJsonString(SceneFile.Options) + "\n";

    /// <summary>A prefab can't have itself inside it.</summary>
    static void RefuseLoop(string reference, IEnumerable<Entity> objects)
    {
        foreach (var entity in objects)
            if (entity.Get<PrefabInstance>() is { } link && Contains(link.Prefab, reference))
                throw new InvalidOperationException($"{entity.Name} is a copy of {Path.GetFileNameWithoutExtension(link.Prefab)}, which is or contains this prefab. Remove it or unpack it first.");
    }

    /// <summary>Writes a prefab's own objects (from <see cref="Open"/>) to its file: every copy then follows. A variant keeps following its base.</summary>
    public static void Save(string reference, Entity root)
    {
        RefuseLoop(reference, root.SelfAndDescendants());
        var node = ToNode(root);
        RecordInner(node);
        Write(reference, node, Load(reference)?.Root);
    }
}
