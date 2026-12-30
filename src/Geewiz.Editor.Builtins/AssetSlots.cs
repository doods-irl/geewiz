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

    /// <summary>A font file for a game's text, or one of the two Geewiz comes with.</summary>
    public static SlotOptions Font(IEditorContext editor, string? path, string empty) => new()
    {
        Empty = empty,
        Hint = path ?? "A .ttf or .otf file in the project",
        Icon = Icons.For("x.ttf"),
        Detail = path is null ? null : Fonts.ErrorOf(path) ?? $"{Fonts.Load(path)!.Name}",
        DetailTone = path is not null && Fonts.ErrorOf(path) is not null ? TextTone.Error : TextTone.Muted,
        Drops = [FileDrop(Fonts.IsFont)],
        DropHint = "Drop the font to use it",
        Items = () => [new PickerItem(Fonts.SemiBold, "Figtree SemiBold", "Comes with Geewiz", Icons.For("x.ttf")), new PickerItem(Fonts.Regular, "Figtree Regular", "Comes with Geewiz", Icons.For("x.ttf")), .. Files(editor, Fonts.IsFont)],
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
                : string.Join(" · ", new[] { (controller.Layers.Sum(l => l.States.Count), "state"), (controller.Layers.Count - 1, "layer"), (controller.Params.Count, "parameter") }
                    .Where(c => c.Item1 > 0).Select(c => $"{c.Item1} {c.Item2}{(c.Item1 == 1 ? "" : "s")}")),
            DetailTone = path is not null && (controller is null || errors > 0) ? TextTone.Error : TextTone.Muted,
            Drops = [FileDrop(AnimatorControllers.IsController)],
            DropHint = "Drop the controller to animate with it",
            Items = () => [new PickerItem(HumanoidMoves.Controller, "Moves", "Built in: plays the right move for whatever a Character Movement does", Icons.For("x.animator")), .. Files(editor, AnimatorControllers.IsController)],
        };
    }

    /// <summary>A model file played for its animations (often one with nothing else in it), with what is in it and whether it fits the character.</summary>
    public static SlotOptions ClipFile(IEditorContext editor, Animator animator, string? path)
    {
        var model = path is null || ClipFiles.IsClip(path) ? null : Models.Load(path);
        var clip = path is null ? null : animator.ClipNamed(animator.Clip);
        var (detail, tone) = path is null ? (null, TextTone.Muted)
            : ClipFiles.IsClip(path) ? clip is null ? (ClipFiles.ErrorOf(path) ?? "Couldn't read it.", TextTone.Error) : ($"{clip.Duration:0.0#} s · made in Geewiz{(animator.IsFitted(clip) ? ", fitted from another skeleton" : "")}", TextTone.Muted)
            : model is null ? (Models.ErrorOf(path) ?? "Couldn't read it.", TextTone.Error)
            : model.Clips.Count == 0 ? ("There are no animations in this file.", TextTone.Error)
            : clip is null ? ("The file has no animation of that name.", TextTone.Error)
            : animator.IsFitted(clip) ? ($"{clip.Duration:0.0#} s · fitted from another skeleton", TextTone.Muted)
            : !animator.Shares(clip) ? ("None of its bones are in this model, and they couldn't be matched as two bodies. Check Body Bones below, for both.", TextTone.Warning)
            : ($"{clip.Duration:0.0#} s", TextTone.Muted);
        return new SlotOptions
        {
            Empty = "None: drop a model or animation file here",
            Hint = path is null ? "Play an animation from another file: another character's, or a file of only animations" : path,
            Icon = Icons.For(ClipFiles.IsClip(path) ? "x.anim" : "x.fbx"),
            Detail = detail,
            DetailTone = tone,
            Drops = [FileDrop(IsClipFile)],
            DropHint = "Drop the file to play its animation",
            Items = () => Files(editor, IsClipFile),
        };
    }

    static bool IsClipFile(string path) => ClipFiles.IsClip(path) || Models.IsModel(path) && !path.EndsWith(".obj", StringComparison.OrdinalIgnoreCase);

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

    /// <summary>A visual script's graph file, with what it holds, or what is wrong with it.</summary>
    public static SlotOptions Graph(IEditorContext editor, string? path)
    {
        var program = path is null ? null : VisualGraphs.Find(path);
        var errors = program?.Problems.Count(p => p.IsError) ?? 0;
        return new SlotOptions
        {
            Empty = "None: drop a .graph file here",
            Hint = path,
            Icon = Icons.For("x.graph"),
            Detail = path is null ? null : program is null ? "There's no file there." : errors > 0 ? $"{errors} problem{(errors == 1 ? "" : "s")} in the graph"
                : $"{program.Graph.Blocks.Count} blocks · {program.Graph.Variables.Count} variable{(program.Graph.Variables.Count == 1 ? "" : "s")}",
            DetailTone = path is not null && (program is null || errors > 0) ? TextTone.Error : TextTone.Muted,
            Drops = [FileDrop(VisualGraphs.IsGraph)],
            DropHint = "Drop the graph to run it",
            Items = () => Files(editor, VisualGraphs.IsGraph),
        };
    }

    /// <summary>Any file of a kind, by its extension.</summary>
    public static SlotOptions OfKind(IEditorContext editor, string extension, string empty) => new()
    {
        Empty = empty,
        Icon = Icons.For("x" + extension),
        Drops = [FileDrop(f => f.EndsWith(extension, StringComparison.OrdinalIgnoreCase))],
        Items = () => Files(editor, f => f.EndsWith(extension, StringComparison.OrdinalIgnoreCase)),
    };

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
    public static SlotOptions Object(IEditorContext editor, Entity? current, Func<Entity, bool>? filter = null, string? needs = null, string? empty = null)
    {
        var scene = editor.Scenes.Active;
        Entity? Parse(string payload) => Guid.TryParse(payload, out var id) && scene.Find(id) is { } found && (filter?.Invoke(found) ?? true) ? found : null;
        return new SlotOptions
        {
            Empty = empty ?? (needs is null ? "None: drag an object here" : $"None: drag an object with a {needs} here"),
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

    /// <summary>A component as a slot names it: "Lamp (Light)", or "Lamp (Light 2)" for the second one on an object.</summary>
    public static string NameOf(Component component)
    {
        var type = component.GetType();
        var before = component.Entity?.Components.TakeWhile(c => c != component).Count(c => c.GetType() == type) ?? 0;
        return $"{component.Entity?.Name} ({type.Name}{(before > 0 ? $" {before + 1}" : "")})";
    }

    /// <summary>
    /// A component in the open scene that a field of <paramref name="type"/> can hold: drag an object that has one from the Hierarchy (its first is taken), or
    /// search the list, which has each one of an object with several. An object without one is refused, and says so.
    /// </summary>
    /// <param name="found">What an empty field will fill itself with.</param>
    public static SlotOptions Component(IEditorContext editor, Type type, Component? current, Component? found = null)
    {
        var scene = editor.Scenes.Active;
        var icon = new Icon(IconShape.Cube, new System.Numerics.Vector4(0.35f, 0.6f, 1f, 1f));
        string? WhyNot(string payload) =>
            EntityOf(editor, payload) is not { } entity ? "That object isn't in this scene."
            : ComponentReferences.Matching(entity, type).Count == 0 ? $"{entity.Name} has no {type.Name}."
            : null;
        return new SlotOptions
        {
            Empty = $"None ({type.Name}): drag an object with one here",
            Hint = (current ?? found)?.Entity is { } on ? PathOf(on) + (current is null ? "\nFound by the field itself. Choose another to use that instead." : "") : null,
            Icon = icon,
            Detail = current is null && found is not null ? "found by itself" : current?.Entity?.Parent is { } parent ? PathOf(parent) : null,
            CanClear = current is not null,
            Drops = [new SlotDrop(PrefabCommands.EntityDragKind, payload => WhyNot(payload) is null, WhyNot)],
            DropHint = $"Drop the object to use its {type.Name}",
            RevealLabel = "Select in Hierarchy",
            Items = () =>
            [
                .. scene.All().OrderBy(PathOf, StringComparer.OrdinalIgnoreCase).SelectMany(e => ComponentReferences.Matching(e, type).Select((c, i) =>
                    new PickerItem(i == 0 ? e.Id.ToString() : $"{e.Id}#{i}", NameOf(c), e.Parent is null ? null : PathOf(e.Parent), icon))),
            ],
        };
    }

    /// <summary>The component a slot's chosen value means: an object's id (its first that fits), or "id#n" for a later one.</summary>
    public static Component? ComponentOf(IEditorContext editor, string value, Type type)
    {
        var parts = value.Split('#');
        var index = parts.Length > 1 && int.TryParse(parts[1], out var n) ? n : 0;
        return EntityOf(editor, parts[0]) is { } entity ? ComponentReferences.Matching(entity, type).ElementAtOrDefault(index) : null;
    }

    /// <summary>The object a slot's chosen value (an id) means, or null.</summary>
    public static Entity? EntityOf(IEditorContext editor, string value) => Guid.TryParse(value, out var id) ? editor.Scenes.Active.Find(id) : null;
}
