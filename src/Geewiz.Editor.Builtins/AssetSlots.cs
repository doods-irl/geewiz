using Geewiz.Core;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// Ready-made <see cref="SlotOptions"/> for the things a component can refer to: images, models, sounds, shaders, scenes and other
/// objects. Every slot in the Inspector is made from these, so they all look the same, show what they hold (images show the
/// image), take drops, and open the same searchable list.
/// </summary>
public static class AssetSlots
{
    // ---------------------------------------------------------------- files

    /// <summary>Project files under Assets/ that <paramref name="match"/> accepts, as picker choices (name, then the folder it is in).</summary>
    public static IReadOnlyList<PickerItem> Files(IEditorContext editor, Func<string, bool> match)
    {
        if (editor.Project.Root is not { } root || !Directory.Exists(Path.Combine(root, "Assets"))) return [];
        return
        [
            .. Directory.EnumerateFiles(Path.Combine(root, "Assets"), "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
                .Where(match)
                .Order(StringComparer.OrdinalIgnoreCase)
                .Select(relative => new PickerItem(relative, Path.GetFileName(relative), Path.GetDirectoryName(relative)?.Replace('\\', '/'), Icons.For(relative))),
        ];
    }

    static SlotDrop FileDrop(Func<string, bool> accepts) => new(ProjectPanel.FileDragKind, accepts);

    /// <summary>The slot for an image: the image itself, its size, and every image in the project to choose from.</summary>
    public static SlotOptions Image(IEditorContext editor, string? path, string empty = "None: drop an image here", string? hint = null)
    {
        var texture = path is null ? null : Textures.Load(path);
        return new SlotOptions
        {
            Empty = empty,
            Hint = path ?? hint,
            Icon = Icons.For("x.png"),
            Thumbnail = texture,
            Detail = path is null ? null : texture is null ? Textures.ErrorOf(path) ?? "Couldn't read it." : $"{texture.Width} × {texture.Height}{(texture.HasAlpha ? " · transparency" : "")}",
            DetailTone = path is not null && texture is null ? TextTone.Error : TextTone.Muted,
            Drops = [FileDrop(Textures.IsImage)],
            DropHint = "Drop the image to use it",
            Items = () => Files(editor, Textures.IsImage),
        };
    }

    /// <summary>A slot for a colour lookup table: a .cube 3D LUT or a lookup strip image.</summary>
    public static SlotOptions Lookup(IEditorContext editor, string? path, string empty = "None: drop a .cube LUT here")
    {
        var texture = path is null ? null : Textures.Load(path);
        var size = texture is null ? 0 : LensEffects.LookupSize(texture.Width, texture.Height);
        return new SlotOptions
        {
            Empty = empty,
            Hint = path ?? "A .cube file from a colour tool or camera maker, or a lookup strip image (256 × 16 or 1024 × 32)",
            Icon = Icons.For("x.png"),
            Detail = path is null ? null : texture is null ? Textures.ErrorOf(path) ?? "Couldn't read it." : size > 0 ? $"A {size}×{size}×{size} table" : "Not a lookup table",
            DetailTone = path is not null && size == 0 ? TextTone.Error : TextTone.Muted,
            Drops = [FileDrop(Textures.IsLookup)],
            DropHint = "Drop the LUT to use it",
            Items = () => Files(editor, Textures.IsLookup),
        };
    }

    /// <summary>A slot that is only ever empty: what you give it (an image from the list or dropped) is acted on, not kept (importing a heightmap).</summary>
    public static SlotOptions ImageToUse(IEditorContext editor, string empty, string dropHint, string? hint = null) => new()
    {
        Empty = empty,
        Hint = hint,
        Drops = [FileDrop(Textures.IsImage)],
        DropHint = dropHint,
        Items = () => Files(editor, Textures.IsImage),
        CanClear = false,
    };

    public static SlotOptions Model(IEditorContext editor, string? path) => new()
    {
        Empty = "None: drop an FBX, OBJ or glTF here",
        Hint = path,
        Icon = Icons.For("x.fbx"),
        Drops = [FileDrop(Models.IsModel)],
        DropHint = "Drop the model to draw it",
        Items = () => Files(editor, Models.IsModel),
    };

    /// <summary>A prefab or a 3D model: what a grid brush places in each cell.</summary>
    public static SlotOptions PrefabOrModel(IEditorContext editor, string? path)
    {
        static bool Accepts(string file) => file.EndsWith(Prefabs.Extension, StringComparison.OrdinalIgnoreCase) || Models.IsModel(file);
        return new()
        {
            Empty = "None: drop a prefab or model here",
            Hint = path,
            Icon = Icons.For(string.IsNullOrEmpty(path) ? "x.prefab" : path),
            Drops = [FileDrop(Accepts)],
            DropHint = "Drop it to place it in each cell",
            Items = () => Files(editor, Accepts),
        };
    }

    public static SlotOptions Clip(IEditorContext editor, string? path)
    {
        var clip = path is null ? null : AudioClips.Load(path);
        return new SlotOptions
        {
            Empty = "None: drop a WAV, OGG or MP3 here",
            Hint = path,
            Icon = Icons.For("x.wav"),
            Detail = path is null ? null : clip is null ? AudioClips.ErrorOf(path) ?? "Couldn't read it." : $"{clip.Duration:0.0#} s · {(clip.Channels == 1 ? "mono" : "stereo")}",
            DetailTone = path is not null && clip is null ? TextTone.Error : TextTone.Muted,
            Drops = [FileDrop(AudioClips.IsAudio)],
            DropHint = "Drop the sound to play it",
            Items = () => Files(editor, AudioClips.IsAudio),
        };
    }

    /// <summary>A data asset (<see cref="DataAsset"/> file) of class <paramref name="type"/>, with its path, or a note when it can't be read.</summary>
    public static SlotOptions DataAsset(IEditorContext editor, Type type, DataAsset? current)
    {
        bool Fits(string file) => DataAssets.IsAsset(file) && DataAssets.TypeNameOf(file) is { } name && ScriptTypes.FindData(name) is { } found && type.IsAssignableFrom(found);
        return new SlotOptions
        {
            Empty = $"None: drop a {type.Name} here",
            Hint = current?.Path,
            Icon = Icons.For("x.asset"),
            Detail = current is null ? null : current.Path is null ? "Made in code: it has no file." : current.GetType() == type ? null : current.GetType().Name,
            DetailTone = TextTone.Muted,
            Drops = [FileDrop(Fits)],
            DropHint = $"Drop the {type.Name} to use it",
            Items = () => Files(editor, Fits),
        };
    }

    /// <summary>An animation controller file (.animator), with what it holds or what is wrong with it.</summary>
    public static SlotOptions Controller(IEditorContext editor, string? path)
    {
        var controller = path is null ? null : AnimatorControllers.Find(path);
        var errors = controller?.Diagnostics.Count(d => d.IsError) ?? 0;
        return new SlotOptions
        {
            Empty = "None: drop an .animator file here",
            Hint = path,
            Icon = Icons.For("x.animator"),
            Detail = path is null ? null : controller is null ? "There's no file there." : errors > 0 ? $"{errors} mistake{(errors == 1 ? "" : "s")} in the file"
                : $"{controller.States.Count} states · {controller.Params.Count} parameters",
            DetailTone = path is not null && (controller is null || errors > 0) ? TextTone.Error : TextTone.Muted,
            Drops = [FileDrop(AnimatorControllers.IsController)],
            DropHint = "Drop the controller to animate with it",
            Items = () => Files(editor, AnimatorControllers.IsController),
        };
    }

    /// <summary>A planning domain file (.htn) in the project, with what it holds, or what is wrong with it.</summary>
    public static SlotOptions Domain(IEditorContext editor, string? path)
    {
        var domain = path is null ? null : HtnDomains.Find(path);
        var errors = domain?.Diagnostics.Count(d => d.IsError) ?? 0;
        return new SlotOptions
        {
            Empty = "None: drop an .htn domain here",
            Hint = path,
            Icon = Icons.For("x.htn"),
            Detail = path is null ? null : domain is null ? "There's no file there." : errors > 0 ? $"{errors} mistake{(errors == 1 ? "" : "s")} in the file"
                : $"{domain.Compounds.Count()} tasks · {domain.Actions.Count(a => a.Line > 0)} actions · {domain.Facts.Count} facts",
            DetailTone = path is not null && (domain is null || errors > 0) ? TextTone.Error : TextTone.Muted,
            Drops = [FileDrop(HtnDomains.IsDomain)],
            DropHint = "Drop the domain to plan with it",
            Items = () => Files(editor, HtnDomains.IsDomain),
        };
    }

    static Icon ShaderIcon(string reference) => reference.Contains('/') ? Icons.For(reference) : Icons.For(new BuiltInItem(BuiltInKind.Shader, reference));

    /// <summary>A shader: built-in ones (named) and the project's .shader files. Not clearable (a renderer always has one).</summary>
    /// <summary>A shader to pick: surface shaders for meshes, or (<paramref name="screen"/>) screen shaders for a camera's list.</summary>
    public static SlotOptions Shader(IEditorContext editor, string reference, string empty = "Choose or drop a shader", bool canClear = false, bool screen = false) => new()
    {
        Empty = empty,
        Hint = reference,
        Icon = ShaderIcon(reference),
        CanClear = canClear,
        Drops = [new SlotDrop(MeshRendererInspector.ShaderDragKind, _ => true), FileDrop(f => f.EndsWith(Shaders.Extension, StringComparison.OrdinalIgnoreCase))],
        DropHint = "Drop the shader to use it",
        Items = () =>
        [
            .. Shaders.Available().Where(r => (Shaders.Find(r)?.IsScreen ?? false) == screen).Select(r => r.Contains('/')
                ? new PickerItem(r, Path.GetFileNameWithoutExtension(r), Path.GetDirectoryName(r)?.Replace('\\', '/'), Icons.For(r), "Project")
                : new PickerItem(r, r, Shaders.Find(r)?.Description, ShaderIcon(r), "Built-in")),
        ],
    };

    /// <summary>A scene file in the project (optionally only of one kind).</summary>
    public static SlotOptions Scene(IEditorContext editor, string? path, string empty, SceneKind? kind = null) => new()
    {
        Empty = empty,
        Hint = path,
        Icon = Icons.For("x.scene"),
        Detail = path is not null && ProjectScenes.List(editor).All(s => s.Path != path && !string.Equals(s.Name, path, StringComparison.OrdinalIgnoreCase)) ? "missing" : null,
        DetailTone = TextTone.Warning,
        Drops = [FileDrop(f => f.EndsWith(SceneFile.Extension, StringComparison.OrdinalIgnoreCase))],
        DropHint = "Drop the scene to use it",
        Items = () =>
        [
            .. ProjectScenes.List(editor).Where(s => kind is null || s.Kind == kind)
                .Select(s => new PickerItem(s.Path, s.Name, s.Kind == SceneKind.World ? Path.GetDirectoryName(s.Path)?.Replace('\\', '/') : s.Kind.ToString().ToLowerInvariant(), Icons.For(s.Path))),
        ],
    };

    /// <summary>Shows a project file in the Project panel (does nothing for built-ins).</summary>
    public static void Reveal(IEditorContext editor, string? path)
    {
        if (path is null || !path.Contains('/') || editor.Project.Root is not { } root) return;
        editor.Selection.Select(new ProjectItem(Path.Combine(root, path)));
    }

    // ---------------------------------------------------------------- objects in the scene

    static string PathOf(Entity e) => e.Parent is null ? e.Name : $"{PathOf(e.Parent)}/{e.Name}";

    /// <summary>Another object in the open scene: drag one from the Hierarchy, or search the list (by name or path). <paramref name="filter"/> limits which objects fit.</summary>
    public static SlotOptions Object(IEditorContext editor, Entity? current, Func<Entity, bool>? filter = null, string? needs = null)
    {
        var scene = editor.Scenes.Active;
        Entity? Parse(string payload) => Guid.TryParse(payload, out var id) && scene.Find(id) is { } found && (filter?.Invoke(found) ?? true) ? found : null;
        return new SlotOptions
        {
            Empty = needs is null ? "None: drag an object here" : $"None: drag an object with a {needs} here",
            Hint = current is null ? null : PathOf(current),
            Icon = new Icon(IconShape.Cube, new System.Numerics.Vector4(0.35f, 0.6f, 1f, 1f)),
            Detail = current?.Parent is null ? null : PathOf(current.Parent),
            Drops = [new SlotDrop(PrefabCommands.EntityDragKind, payload => Parse(payload) is not null)],
            DropHint = "Drop the object to use it",
            RevealLabel = "Select in Hierarchy",
            Items = () =>
            [
                .. scene.All().Where(e => filter?.Invoke(e) ?? true).OrderBy(e => PathOf(e), StringComparer.OrdinalIgnoreCase)
                    .Select(e => new PickerItem(e.Id.ToString(), e.Name, e.Parent is null ? null : PathOf(e.Parent), new Icon(IconShape.Cube, new System.Numerics.Vector4(0.35f, 0.6f, 1f, 1f)))),
            ],
        };
    }

    /// <summary>The object a slot's chosen value (an id) means, or null.</summary>
    public static Entity? EntityOf(IEditorContext editor, string value) => Guid.TryParse(value, out var id) ? editor.Scenes.Active.Find(id) : null;
}
