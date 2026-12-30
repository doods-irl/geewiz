using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>
/// Reads and writes .scene files: indented JSON with entities nested as they are in the hierarchy, so
/// scenes diff and merge reasonably in git.
/// </summary>
public static class SceneFile
{
    public const string Extension = ".scene";

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        IncludeFields = true, // System.Numerics vectors store their components in fields
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(), new DataAssetConverter() },
    };

    /// <summary>The options scene and prefab files are written with.</summary>
    internal static JsonSerializerOptions Options => Json;

    public static string Serialize(Scene scene) => TimelinePreview.Without(scene, () => JsonSerializer.Serialize(scene, Json)) + "\n";

    public static Scene Deserialize(string json)
    {
        var scene = Read(json);
        ComponentConverter.ResolveEntityReferences(scene);
        return scene;
    }

    static Scene Read(string json)
    {
        var scene = JsonSerializer.Deserialize<Scene>(json, Json) ?? throw new InvalidDataException("The scene file is empty.");
        if (scene.Format > Scene.CurrentFormat)
            throw new InvalidDataException($"Scene format {scene.Format} is newer than this editor understands ({Scene.CurrentFormat}).");
        scene.Relink();
        return scene;
    }

    /// <summary>A copy of a component for another scene: its values, with any object references pointing at that scene's objects of the same id (null where there are none).</summary>
    public static Component CopyComponent(Component source, Scene into)
    {
        var json = JsonSerializer.Serialize(source, typeof(Component), Json);
        var copy = JsonSerializer.Deserialize<Component>(json, Json)!;
        ComponentConverter.ResolveEntityReferences(into);
        copy.Enabled = source.Enabled;
        copy.CopiedFrom(source);
        return copy;
    }

    /// <summary>A complete copy of a scene with the same ids (Play mode runs on one so Stop can restore the original).</summary>
    public static Scene Copy(Scene scene)
    {
        var copy = CopyUnlinked(scene, out var links, Serialize(scene));
        if (links is null) return copy;
        ValueJson.Adopt(links);
        ComponentConverter.ResolveEntityReferences(copy);
        return copy;
    }

    /// <summary>A copy whose fields don't yet point at the objects they name: those may be in another scene, which <paramref name="links"/> are then resolved in.</summary>
    internal static Scene CopyUnlinked(Scene scene, out List<Action<Scene>>? links, string? json = null)
    {
        var before = ValueJson.TakePending();
        var copy = Read(json ?? JsonSerializer.Serialize(scene, Json));
        links = ValueJson.TakePending();
        if (before is not null) ValueJson.Adopt(before);
        var originals = scene.All().ToDictionary(e => e.Id);
        foreach (var entity in copy.All())
            if (originals.TryGetValue(entity.Id, out var original)) NotifyCopied(original, entity);
        return copy;
    }

    /// <summary>Tells each component of a copied entity which component it was copied from (see <see cref="Component.CopiedFrom"/>).</summary>
    static void NotifyCopied(Entity original, Entity copy)
    {
        for (var i = 0; i < Math.Min(original.Components.Count, copy.Components.Count); i++)
            if (original.Components[i].GetType() == copy.Components[i].GetType()) copy.Components[i].CopiedFrom(original.Components[i]);
    }

    /// <summary>
    /// Re-creates every script component from its saved fields, using the current <see cref="ScriptTypes"/>.
    /// Called after scripts recompile: old instances (and their types) are replaced, missing scripts become
    /// real ones once they compile, and scripts that no longer exist become missing ones.
    /// </summary>
    /// <returns>Each replaced component with its replacement.</returns>
    public static IReadOnlyList<(Component Old, Component New)> RebindScripts(Scene scene)
    {
        var replaced = new List<(Component, Component)>();
        // All are written before any is replaced: a script can point at another, which has to be on its object still to be written.
        var saved = scene.All().SelectMany(e => e.Components).Where(c => c is Script or MissingScript)
            .ToDictionary(c => c, c => JsonSerializer.Serialize(c, typeof(Component), Json));
        foreach (var entity in scene.All())
        {
            for (var i = 0; i < entity.Components.Count; i++)
            {
                var component = entity.Components[i];
                if (!saved.TryGetValue(component, out var json)) continue;
                var fresh = JsonSerializer.Deserialize<Component>(json, Json)!;
                component.Entity = null;
                fresh.Entity = entity;
                entity.Components[i] = fresh;
                replaced.Add((component, fresh));
            }
        }
        foreach (var component in scene.All().SelectMany(e => e.Components).Where(c => c is not (Script or MissingScript)).ToList()) DataAssets.Rebind(component);
        ComponentConverter.ResolveEntityReferences(scene);
        return replaced;
    }

    /// <summary>Loads a scene; prefab instances are brought up to date with their prefabs (keeping their overrides).</summary>
    public static Scene Load(string path)
    {
        var scene = Deserialize(File.ReadAllText(path));
        Prefabs.RefreshAll(scene);
        return scene;
    }

    /// <summary>Writes atomically (temp file, then move), so a crash never leaves half a scene.</summary>
    public static void Save(Scene scene, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var text = TimelinePreview.Without(scene, () =>
        {
            Prefabs.RecordOverrides(scene); // what each prefab instance changed, so later prefab edits can reach it (and nothing a timeline is only showing)
            foreach (var terrain in scene.All().SelectMany(e => e.Components.OfType<Terrain>())) terrain.PrepareToSave(); // tiles go to their folder; the scene keeps the path
            return Serialize(scene);
        });
        var temp = path + ".tmp";
        File.WriteAllText(temp, text);
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>A deep copy of an entity and its children, with new ids, not yet in any scene.</summary>
    public static Entity Clone(Entity entity)
    {
        var node = JsonSerializer.SerializeToNode(entity, Json)!;
        StripIds(node);
        var copy = node.Deserialize<Entity>(Json)!;
        Relink(copy);
        foreach (var (from, to) in entity.SelfAndDescendants().Zip(copy.SelfAndDescendants())) NotifyCopied(from, to);
        if (entity.Scene is { } source) ComponentConverter.ResolveEntityReferences(source); // references keep pointing where they did
        return copy;

        static void StripIds(JsonNode node)
        {
            if (node is not JsonObject obj) return;
            obj.Remove("id");
            if (obj["children"] is JsonArray children)
                foreach (var child in children) StripIds(child!);
        }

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
}
