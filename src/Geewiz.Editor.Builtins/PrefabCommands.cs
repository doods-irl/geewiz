using System.Numerics;
using Geewiz.Core;

namespace Geewiz.Editor.Builtins;

/// <summary>Making prefabs from objects and placing instances, shared by the Hierarchy, Scene view and Project panel.</summary>
public static class PrefabCommands
{
    /// <summary>Drag-and-drop kind for objects dragged out of the Hierarchy (payload: the entity's id).</summary>
    public const string EntityDragKind = "geewiz.entity";

    /// <summary>A .prefab or a 3D model file (FBX, OBJ, glTF) dropped on the previous item (its project-relative path).</summary>
    public static string? DroppedPrefab(Gui gui) =>
        gui.DropTarget(ProjectPanel.FileDragKind) is { } file && (file.EndsWith(Prefabs.Extension, StringComparison.OrdinalIgnoreCase) || Models.IsModel(file)) ? file : null;

    /// <summary>An object dragged from the Hierarchy and dropped on the previous item.</summary>
    public static Entity? DroppedEntity(Gui gui, IEditorContext editor) =>
        gui.DropTarget(EntityDragKind) is { } id && Guid.TryParse(id, out var guid) ? editor.Scenes.Active.Find(guid) : null;

    /// <summary>Places an instance of a prefab (undoable) under <paramref name="parent"/>, optionally at a world position.</summary>
    public static Entity? Place(IEditorContext editor, string reference, Entity? parent = null, Vector3? position = null)
    {
        if (Models.IsModel(reference)) return PlaceModel(editor, reference, parent, position);
        if (editor.Scenes.EditingPrefab is { } editing && Prefabs.Contains(reference, editing))
        {
            Log.Warning($"{Path.GetFileNameWithoutExtension(reference)} can't go inside {Path.GetFileNameWithoutExtension(editing)}: a prefab can't have itself inside it.");
            return null;
        }
        if (Prefabs.Instantiate(reference) is not { } instance)
        {
            Log.Warning($"Couldn't read the prefab {reference}.");
            return null;
        }
        if (position is { } p) instance.Transform.Position = p;
        return editor.Scenes.AddEntity(instance, parent);
    }

    /// <summary>
    /// Places a 3D model (undoable): one object drawing the whole model when it's a single mesh, else an object per
    /// part, arranged as in the file, each drawing its part in its material's colour.
    /// </summary>
    public static Entity? PlaceModel(IEditorContext editor, string reference, Entity? parent = null, Vector3? position = null)
    {
        if (Models.Load(reference) is not { } model)
        {
            Log.Warning($"Couldn't read the model {reference}: {Models.ErrorOf(reference)}");
            return null;
        }
        if (model.Clips.Count > 0 && model.Parts.All(p => p.Mesh is null))
        {
            Log.Warning($"{Path.GetFileName(reference)} has only animations in it, so there is nothing to place. Select a character and drop it on its Animator's Animation File.");
            return null;
        }
        var scratch = new Scene(); // builds the tree before it goes into the real scene in one undoable step
        var root = new Entity { Name = model.Name };
        scratch.Attach(root, null);
        var meshes = model.Parts.Where(p => p.Mesh is not null).ToList();
        if (model.Skins.Count > 0 || model.Clips.Count > 0)
        {
            // A rigged or animated model is one object drawing the whole model, so an Animator can pose it.
            root.Add(Renderer(reference, null, meshes.FirstOrDefault()?.Color ?? new Vector4(0.8f, 0.8f, 0.8f, 1), model.Texture));
            root.Add(new Animator { Clip = model.Clips.FirstOrDefault()?.Name });
        }
        else if (meshes.Count == 1 && model.Parts.Count == 1)
        {
            root.Add(Renderer(reference, null, meshes[0].Color, meshes[0].Texture)); // its own transform is folded into the whole-model mesh
        }
        else
        {
            var made = new Entity[model.Parts.Count];
            for (var i = 0; i < model.Parts.Count; i++)
            {
                var part = model.Parts[i];
                var entity = new Entity { Name = part.Name };
                ApplyTransform(entity, part.Local);
                if (part.Mesh is not null) entity.Add(Renderer(reference, part.Name, part.Color, part.Texture));
                scratch.Attach(entity, part.Parent >= 0 ? made[part.Parent] : root);
                made[i] = entity;
            }
        }
        scratch.Detach(root);
        if (position is { } p) root.Transform.Position = p;
        Log.Info($"Placed {model.Name}: {model.TriangleCount:N0} triangles in {meshes.Count} mesh{(meshes.Count == 1 ? "" : "es")}.");
        return editor.Scenes.AddEntity(root, parent);
    }

    static MeshRenderer Renderer(string model, string? part, Vector4 color, string? texture)
    {
        var renderer = new MeshRenderer { Model = model, ModelPart = part };
        renderer.Color = color;
        if (texture is not null) renderer.Textures["Texture"] = texture; // the built-in shaders' image slot
        return renderer;
    }

    static void ApplyTransform(Entity entity, Matrix4x4 local)
    {
        if (!Matrix4x4.Decompose(local, out var scale, out var rotation, out var translation)) return;
        entity.Transform.Position = translation;
        entity.Transform.Rotation = Transform.ToEulerDegrees(rotation);
        entity.Transform.Scale = scale;
    }

    // ---------------------------------------------------------------- changing a copy or its prefab, undoably

    /// <summary>Saves a copy's changes into its prefab (all, or just <paramref name="only"/>); every copy in the scene follows at once.</summary>
    public static void Apply(IEditorContext editor, Entity root, IReadOnlyCollection<string>? only = null) =>
        Change(editor, root, $"Apply {root.Name} to Its Prefab", () =>
        {
            if (only is null) Prefabs.Apply(root);
            else Prefabs.ApplyOnly(root, only);
        });

    /// <summary>Takes a copy back to its prefab, keeping where it is placed.</summary>
    public static void Revert(IEditorContext editor, Entity root) =>
        Change(editor, root, $"Revert {root.Name}", () => Prefabs.Revert(editor.Scenes.Active, root));

    /// <summary>Takes one field (and what is under it) back to the prefab's value.</summary>
    public static void RevertField(IEditorContext editor, Entity root, string key) =>
        Change(editor, root, $"Revert {key[(key.LastIndexOf('/') + 1)..]} on {root.Name}", () => Prefabs.Revert(editor.Scenes.Active, root, key));

    public static void RevertSelected(IEditorContext editor, Entity root, IReadOnlyCollection<string> keys) =>
        Change(editor, root, $"Revert Changes on {root.Name}", () => Prefabs.RevertSelected(editor.Scenes.Active, root, keys));

    /// <summary>Turns a copy into plain objects.</summary>
    public static void Unpack(IEditorContext editor, Entity root) => Change(editor, root, $"Unpack {root.Name}", () => Prefabs.Unpack(root));

    /// <summary>One undo step for the copy and, when it changed, the prefab's file with every other copy in the scene.</summary>
    static void Change(IEditorContext editor, Entity root, string name, Action change)
    {
        if (editor.PlayMode.IsPlaying || root.Get<PrefabInstance>() is not { } link) return;
        var (scene, reference) = (editor.Scenes.Active, link.Prefab);
        Prefabs.UpdateCopies(scene); // from here on every copy is known to follow the prefab as it is now
        var (before, fileBefore) = (Prefabs.Remember(root), Prefabs.ReadText(reference));
        try { change(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Log.Error($"Couldn't change {Path.GetFileNameWithoutExtension(reference)}: {e.Message}");
            Prefabs.Restore(scene, root, before);
            return;
        }
        var (after, fileAfter) = (Prefabs.Remember(root), Prefabs.ReadText(reference));
        Prefabs.UpdateCopies(scene, except: root);
        editor.Undo.Record(new UndoableAction(name, () => Go(after, fileBefore, fileAfter), () => Go(before, fileAfter, fileBefore)));

        void Go(Prefabs.Snapshot state, string? expected, string? wanted)
        {
            if (expected != wanted && wanted is not null)
            {
                if (Prefabs.ReadText(reference) == expected) Prefabs.WriteText(reference, wanted);
                else Log.Warning($"{reference} was changed since, so its file is left as it is. Only {root.Name} went back.");
            }
            Prefabs.Restore(scene, root, state);
            Prefabs.UpdateCopies(scene, except: root);
        }
    }

    /// <summary>Opens a prefab by itself in the Hierarchy and Scene view; <see cref="IScenes.ClosePrefab"/> goes back to the scene.</summary>
    public static bool Open(IEditorContext editor, string reference) => editor.Scenes.OpenPrefab(reference);

    /// <summary>Saves an object as "Name.prefab" in <paramref name="folder"/> and links it to the new prefab.</summary>
    public static string? Create(IEditorContext editor, Entity entity, string folder)
    {
        if (editor.Project.Root is not { } root) return null;
        if (editor.PlayMode.IsPlaying)
        {
            Log.Warning("Stop Play mode before making prefabs: changes made while playing are thrown away.");
            return null;
        }
        if (editor.Scenes.EditingPrefab is not null && entity.Parent is null)
        {
            Log.Warning($"{entity.Name} is the prefab being edited. Make a prefab from something inside it, or duplicate its file.");
            return null;
        }
        var safe = string.Concat(entity.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim();
        var path = ProjectFiles.UniquePath(folder, safe.Length == 0 ? "Prefab" : safe, Prefabs.Extension);
        var reference = Path.GetRelativePath(root, path).Replace('\\', '/');
        try
        {
            Prefabs.Create(entity, reference);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Error($"Couldn't save the prefab: {e.Message}");
            return null;
        }
        editor.Scenes.MarkDirty();
        Log.Info($"Made the prefab {reference} from {entity.Name}. Changes to it reach every copy; drag it into the Hierarchy or Scene view to place more.");
        return path;
    }
}
