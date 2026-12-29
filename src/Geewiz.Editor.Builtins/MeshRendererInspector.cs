using System.Numerics;
using Geewiz.Core;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// The MeshRenderer's Inspector: its shape and shadow switches; then its shader stack: the base shader and
/// the layers drawn over it, each with a slot to pick one or drop a .shader onto, and its settings. Headers
/// drag up and down to reorder (whatever ends up first is the base) and have a right-click menu.
/// </summary>
public static class MeshRendererInspector
{
    /// <summary>Drag-and-drop kind for shaders (payload: a built-in name or a project path).</summary>
    public const string ShaderDragKind = "geewiz.shader";

    /// <summary>A shader dropped on the previous item: a built-in one, or a project .shader file.</summary>
    public static string? DroppedShader(Gui gui)
    {
        if (gui.DropTarget(ShaderDragKind) is { } builtIn) return builtIn;
        return gui.DropTarget(ProjectPanel.FileDragKind) is { } file && file.EndsWith(Shaders.Extension, StringComparison.OrdinalIgnoreCase) ? file : null;
    }

    static bool IsDraggingShader(Gui gui) =>
        gui.IsDragging(ShaderDragKind) || gui.DragPayload(ProjectPanel.FileDragKind)?.EndsWith(Shaders.Extension, StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>
    /// What's drawn: a primitive shape, or a 3D model file dropped on the Model slot (from the Project panel), all of
    /// it or one part.
    /// </summary>
    static void DrawMesh(Gui gui, IEditorContext editor, MeshRenderer renderer, MemberEditor members, Dictionary<string, InspectorMember> rendererMembers)
    {
        if (LevelBlock.MeshOf(renderer.Entity) is { } block)
        {
            gui.Text($"Draws the Level Block · {block.TriangleCount:N0} triangles", TextTone.Muted);
            return;
        }
        if (renderer.Model is null) members.Draw(gui, editor, renderer, rendererMembers[nameof(MeshRenderer.Shape)], style: FieldStyle.Segmented);

        var result = gui.Slot("Model", renderer.Model is { } modelPath ? Path.GetFileName(modelPath) : null, AssetSlots.Model(editor, renderer.Model));
        if (result.Chosen is { } chosen) { SetModel(editor, renderer, chosen, null); return; }
        if (result.Cleared) { SetModel(editor, renderer, null, null); return; }
        if (result.Reveal) AssetSlots.Reveal(editor, renderer.Model);
        if (renderer.Model is null) return;

        if (Models.Load(renderer.Model) is not { } model)
        {
            gui.Text(Models.ErrorOf(renderer.Model) ?? "Couldn't read it.", TextTone.Error);
            return;
        }
        var parts = model.Parts.Where(p => p.Mesh is not null).Select(p => p.Name).ToList();
        if (parts.Count > 1 || renderer.ModelPart is not null)
        {
            var options = new List<string> { "Whole model" };
            options.AddRange(parts);
            var choice = renderer.ModelPart is { } part ? Math.Max(0, options.IndexOf(part)) : 0;
            if (gui.Dropdown("Part", ref choice, options)) SetModel(editor, renderer, renderer.Model, choice == 0 ? null : options[choice]);
        }
        var mesh = renderer.Mesh();
        gui.Text($"{mesh.TriangleCount:N0} triangles · {mesh.Bounds.Size.X:0.##} × {mesh.Bounds.Size.Y:0.##} × {mesh.Bounds.Size.Z:0.##} m", TextTone.Muted);
    }

    static void SetModel(IEditorContext editor, MeshRenderer renderer, string? model, string? part)
    {
        var before = (renderer.Model, renderer.ModelPart);
        var texturesBefore = new Dictionary<string, string>(renderer.Textures);
        // A model with an image paints the renderer with it, unless it already has one.
        var loaded = model is null ? null : Models.Load(model);
        var image = part is not null ? loaded?.Part(part)?.Texture ?? loaded?.Texture : loaded?.Texture;
        editor.Undo.Execute(model is null ? "Clear Model" : "Set Model",
            () =>
            {
                (renderer.Model, renderer.ModelPart) = (model, part);
                if (image is not null && !renderer.Textures.ContainsKey("Texture")) renderer.Textures["Texture"] = image;
                editor.Scenes.MarkDirty();
            },
            () => { (renderer.Model, renderer.ModelPart) = before; renderer.Textures = new(texturesBefore); editor.Scenes.MarkDirty(); });
    }

    static readonly string[] ShadowChoices = ["None", "Cast", "Receive", "Both"];

    /// <summary>The two shadow switches as one choice: does it block light (cast), show shadows (receive), neither or both.</summary>
    public static int ShadowChoice(MeshRenderer renderer) => (renderer.CastShadows ? 1 : 0) + (renderer.ReceiveShadows ? 2 : 0);

    static void DrawShadows(Gui gui, IEditorContext editor, MeshRenderer renderer)
    {
        var choice = ShadowChoice(renderer);
        if (!gui.Segmented("Shadows", ref choice, ShadowChoices)) return;
        var (castBefore, receiveBefore) = (renderer.CastShadows, renderer.ReceiveShadows);
        var (cast, receive) = ((choice & 1) != 0, (choice & 2) != 0);
        editor.Undo.Execute($"Shadows: {ShadowChoices[choice]}",
            () => { (renderer.CastShadows, renderer.ReceiveShadows) = (cast, receive); editor.Scenes.MarkDirty(); },
            () => { (renderer.CastShadows, renderer.ReceiveShadows) = (castBefore, receiveBefore); editor.Scenes.MarkDirty(); });
    }

    [ComponentInspector(typeof(MeshRenderer))]
    public static void Draw(Gui gui, IEditorContext editor, MeshRenderer renderer, MemberEditor members)
    {
        var rendererMembers = ReflectionInspector.Members(typeof(MeshRenderer)).ToDictionary(m => m.Name);
        DrawMesh(gui, editor, renderer, members, rendererMembers);
        DrawShadows(gui, editor, renderer);
        members.Draw(gui, editor, renderer, rendererMembers[nameof(MeshRenderer.ReceiveDecals)]);
        gui.Tooltip("Shows the scene's decals. Turn it off for things that move through them, such as a character walking over a stain");
        DrawLevels(gui, editor, renderer, members, rendererMembers);
        if (gui.Section("Preview", defaultOpen: false)) MaterialPreview.Draw(gui, editor, renderer); // closed: nothing is drawn until you ask

        // The shader stack, bottom first: the base shader, then layers drawn over it. Every entry can be
        // dragged by its header to another place; whatever ends up first is the base.
        var count = 1 + renderer.Layers.Count;
        if (IsDraggingStack(gui, renderer)) gui.Text("Drop on another shader's header to move it there. The top one is the base.", TextTone.Success);
        for (var i = 0; i < count; i++)
        {
            using var id = gui.Id($"shader{i}");
            if (!DrawEntry(gui, editor, renderer, i, members)) break; // the stack changed; the rest draws next frame
        }

        DrawAddLayer(gui, editor, renderer);
    }

    /// <summary>Levels of detail: the switch, then the levels and how many triangles each saves (once they have been made).</summary>
    static void DrawLevels(Gui gui, IEditorContext editor, MeshRenderer renderer, MemberEditor members, Dictionary<string, InspectorMember> all)
    {
        members.Draw(gui, editor, renderer, all[nameof(MeshRenderer.LevelsOfDetail)]);
        gui.Tooltip("Draw coarser copies of the mesh when it is far away, made by simplifying it. Animated models use generated detail levels");
        if (!renderer.LevelsOfDetail) return;
        members.Draw(gui, editor, renderer, all[nameof(MeshRenderer.Lods)]);
        members.Draw(gui, editor, renderer, all[nameof(MeshRenderer.CullDistance)], min: 0, max: 5000);
        gui.Tooltip("Not drawn at all beyond this many metres (0: always drawn)");
        var mesh = renderer.Mesh();
        var counts = renderer.Lods.Select(l => mesh.IsSkinned ? mesh.PosedLevel(l.Detail).TriangleCount.ToString("N0") : string.IsNullOrEmpty(l.Model) ? MeshLevels.Get(mesh, l.Detail)?.TriangleCount.ToString("N0") ?? "…" : "model").ToList();
        gui.Text($"Triangles: {mesh.TriangleCount:N0} → {string.Join(" → ", counts)}", TextTone.Muted);
    }

    static string NameOf(IShaderSettings settings) => Shaders.Find(settings.Shader)?.Name ?? Path.GetFileNameWithoutExtension(settings.Shader);

    /// <summary>Drag-and-drop kind for reordering a renderer's shaders (payload: "renderer id:index").</summary>
    public const string StackDragKind = "geewiz.shaderStack";

    static string RendererKey(MeshRenderer renderer) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(renderer).ToString();

    static bool IsDraggingStack(Gui gui, MeshRenderer renderer) =>
        gui.DragPayload(StackDragKind) is { } payload && payload.StartsWith(RendererKey(renderer) + ":", StringComparison.Ordinal);

    /// <summary>One shader in the stack: a header to drag, drop onto, switch on and off, or remove; then its slot and settings.</summary>
    /// <returns>False when the stack was changed (moved or removed).</returns>
    static bool DrawEntry(Gui gui, IEditorContext editor, MeshRenderer renderer, int index, MemberEditor members)
    {
        var count = 1 + renderer.Layers.Count;
        IShaderSettings settings = index == 0 ? renderer : renderer.Layers[index - 1];
        var changed = false;

        void Header()
        {
            gui.DragSource(StackDragKind, $"{RendererKey(renderer)}:{index}", NameOf(settings));
            gui.Tooltip(index == 0 ? "The base shader. Drag headers up or down to reorder; right-click for more." : "Drawn over the shaders above it. Drag to reorder; right-click for more.");
            if (gui.DropTarget(StackDragKind) is { } payload && payload.Split(':') is [var who, var from]
                && who == RendererKey(renderer) && int.TryParse(from, out var fromIndex) && fromIndex != index)
            {
                MoveShader(editor, renderer, fromIndex, index);
                changed = true;
            }
            AcceptDrop(gui, editor, settings); // a shader dropped on a header replaces that one
            if (gui.ContextMenu("##stackMenu"))
            {
                if (gui.MenuItem("Move Up", enabled: index > 0)) { MoveShader(editor, renderer, index, index - 1); changed = true; }
                if (gui.MenuItem("Move Down", enabled: index < count - 1)) { MoveShader(editor, renderer, index, index + 1); changed = true; }
                if (gui.MenuItem("Remove", enabled: count > 1)) { RemoveEntry(editor, renderer, index); changed = true; }
                gui.EndContextMenu();
            }
        }

        bool open, closed;
        if (index == 0)
        {
            open = gui.Section($"Shader: {NameOf(settings)}##stack", out closed, defaultOpen: true, onHeader: Header);
        }
        else
        {
            var layer = renderer.Layers[index - 1];
            var enabled = layer.Enabled;
            open = gui.Section($"Layer {index}: {NameOf(layer)}##stack", ref enabled, out closed, defaultOpen: true, onHeader: Header);
            if (enabled != layer.Enabled)
                editor.Undo.Execute($"{(enabled ? "Enable" : "Disable")} {NameOf(layer)} Layer", () => layer.Enabled = enabled, () => layer.Enabled = !enabled);
        }
        if (changed) return false;
        if (closed)
        {
            if (count > 1) { RemoveEntry(editor, renderer, index); return false; }
            Log.Warning("A MeshRenderer needs a shader. Pick another one in the slot instead.");
        }
        if (!open) return true;

        using var indent = gui.Indent();
        DrawSettings(gui, editor, settings, members, index == 0 ? null : renderer.Layers[index - 1]);
        return true;
    }

    static void DrawAddLayer(Gui gui, IEditorContext editor, MeshRenderer renderer)
    {
        // Draws another shader over this one: Rim Glow over Lit, say. A slot that is always empty: what you give it is added.
        var result = gui.Slot("Add Layer", null, AssetSlots.Shader(editor, "", "Choose or drop a shader to draw on top"));
        if (result.Chosen is { } chosen) AddLayer(editor, renderer, chosen);
    }

    /// <summary>The slot, then the shader's description, problems, settings and buttons.</summary>
    /// <summary>A shader slot and the shader's settings for anything that carries them (a renderer, a layer, a painter's brush).</summary>
    internal static void DrawSettings(Gui gui, IEditorContext editor, IShaderSettings settings, MemberEditor members, ShaderLayer? layer, bool screen = false)
    {
        DrawSlot(gui, editor, settings, screen);
        var shader = Shaders.Find(settings.Shader);
        if (shader is null)
        {
            gui.Text($"Can't find the shader \"{settings.Shader}\". It draws in magenta until you pick another.", TextTone.Warning);
            return;
        }
        if (shader.Description is { } description) gui.Paragraph(description, TextTone.Muted);
        if (shader.Error is { } error)
        {
            gui.Text($"{settings.Shader}, {error}", TextTone.Error);
            return;
        }
        if (shader.CompileError is { } compile) gui.Paragraph(compile, TextTone.Error);
        if (screen != shader.IsScreen)
            gui.Paragraph(screen ? "This is a surface shader: a camera's list takes screen shaders (with a screen block)." : "This is a screen shader: it goes in a camera's list of screen shaders, not on a mesh.", TextTone.Warning);
        if (layer is not null && !screen && shader.Blend == ShaderBlend.Opaque)
            gui.Paragraph("This shader is opaque, so as a layer it covers everything under it. Layers are usually additive (Rim Glow, Additive Glow), transparent or multiply shaders.", TextTone.Warning);

        foreach (var property in shader.Properties)
        {
            if (property.Kind == ShaderPropertyKind.Texture)
            {
                DrawTexture(gui, editor, settings, property, members);
                continue;
            }
            members.Draw(gui, editor, settings, MemberFor(property), min: property.Min, max: property.Max);
            if (property.Tooltip is { } tooltip) gui.Tooltip(tooltip);
        }
        if (shader.Properties.Count == 0) gui.Text("This shader has no settings.", TextTone.Muted);

        DrawShaderActions(gui, editor, settings, shader);
    }

    static void DrawSlot(Gui gui, IEditorContext editor, IShaderSettings settings, bool screen = false)
    {
        var result = gui.Slot("Shader", NameOf(settings), AssetSlots.Shader(editor, settings.Shader, screen: screen));
        if (result.Chosen is { } shader) SetShader(editor, settings, shader);
        if (result.Reveal) AssetSlots.Reveal(editor, settings.Shader);
    }

    static void AcceptDrop(Gui gui, IEditorContext editor, IShaderSettings settings)
    {
        if (DroppedShader(gui) is { } dropped) SetShader(editor, settings, dropped);
    }

    static void DrawShaderActions(Gui gui, IEditorContext editor, IShaderSettings settings, Shader shader)
    {
        var any = false;
        if (shader.IsBuiltIn && editor.Project.Root is not null)
        {
            if (gui.Button("Copy to Assets to Edit")) CopyToAssets(editor, settings, shader);
            gui.Tooltip("Built-in shaders can't change. This copies it into Assets/Shaders/ and uses the copy.");
            any = true;
        }
        else if (!shader.IsBuiltIn && editor.Project.Root is { } root)
        {
            if (gui.Button("Edit Shader")) editor.Project.OpenInCodeEditor(Path.Combine(root, shader.Reference));
            any = true;
        }
        if (settings.Properties.Count > 0)
        {
            if (any) gui.SameLine();
            if (gui.Button("Reset Settings"))
            {
                var before = new Dictionary<string, float[]>(settings.Properties);
                var texturesBefore = new Dictionary<string, string>(settings.Textures);
                editor.Undo.Execute("Reset Shader Settings", () => { settings.Properties.Clear(); settings.Textures.Clear(); },
                    () => { settings.Properties = new(before); settings.Textures = new(texturesBefore); });
            }
            gui.Tooltip("Back to the shader's defaults");
        }
    }

    // ---------------------------------------------------------------- undoable changes

    static string ShortName(string reference) => Shaders.DisplayName(reference).Split("  ")[0];

    /// <summary>Switches shader, keeping settings (shared names like Color carry over; the rest wait in case you switch back).</summary>
    public static void SetShader(IEditorContext editor, IShaderSettings settings, string reference)
    {
        if (reference == settings.Shader) return;
        var before = settings.Shader;
        editor.Undo.Execute($"Use {ShortName(reference)} Shader", () => settings.Shader = reference, () => settings.Shader = before);
    }

    public static ShaderLayer AddLayer(IEditorContext editor, MeshRenderer renderer, string reference)
    {
        var layer = new ShaderLayer { Shader = reference };
        editor.Undo.Execute($"Add {ShortName(reference)} Layer", () => renderer.Layers.Add(layer), () => renderer.Layers.Remove(layer));
        return layer;
    }

    public static void RemoveLayer(IEditorContext editor, MeshRenderer renderer, ShaderLayer layer)
    {
        var index = renderer.Layers.IndexOf(layer);
        if (index < 0) return;
        editor.Undo.Execute($"Remove {ShortName(layer.Shader)} Layer",
            () => renderer.Layers.Remove(layer),
            () => renderer.Layers.Insert(Math.Min(index, renderer.Layers.Count), layer));
    }

    /// <summary>Moves a shader within the stack (0 is the base), undoably.</summary>
    public static void MoveShader(IEditorContext editor, MeshRenderer renderer, int from, int to)
    {
        var count = 1 + renderer.Layers.Count;
        if (from == to || from < 0 || to < 0 || from >= count || to >= count) return;
        var before = renderer.ShaderStack;
        var name = NameOf(from == 0 ? renderer : renderer.Layers[from - 1]);
        renderer.MoveShader(from, to);
        var after = renderer.ShaderStack;
        editor.Undo.Record(new UndoableAction($"Move {name} Shader", () => renderer.ShaderStack = after, () => renderer.ShaderStack = before));
    }

    /// <summary>Removes a shader from the stack (the next one up becomes the base if the base goes), undoably.</summary>
    public static void RemoveEntry(IEditorContext editor, MeshRenderer renderer, int index)
    {
        var stack = renderer.ShaderStack.ToList();
        if (stack.Count < 2 || index < 0 || index >= stack.Count) return;
        var before = renderer.ShaderStack;
        var name = stack[index].Shader;
        stack.RemoveAt(index);
        renderer.ShaderStack = stack;
        var after = renderer.ShaderStack;
        editor.Undo.Record(new UndoableAction($"Remove {ShortName(name)} Shader", () => renderer.ShaderStack = after, () => renderer.ShaderStack = before));
    }

    public static void MoveLayer(IEditorContext editor, MeshRenderer renderer, int from, int to)
    {
        if (from == to || from < 0 || to < 0 || from >= renderer.Layers.Count || to >= renderer.Layers.Count) return;
        var layer = renderer.Layers[from];
        editor.Undo.Execute($"Move {ShortName(layer.Shader)} Layer",
            () => { renderer.Layers.Remove(layer); renderer.Layers.Insert(to, layer); },
            () => { renderer.Layers.Remove(layer); renderer.Layers.Insert(from, layer); });
    }

    static void CopyToAssets(IEditorContext editor, IShaderSettings settings, Shader shader)
    {
        if (CopyShaderToAssets(editor, shader) is { } reference) SetShader(editor, settings, reference);
    }

    /// <summary>Copies a built-in shader into Assets/Shaders/ as "My Name.shader" to change; returns its reference.</summary>
    public static string? CopyShaderToAssets(IEditorContext editor, Shader shader)
    {
        if (editor.Project.Root is not { } root || Shaders.BuiltInSource(shader.Name) is not { } source)
        {
            Log.Warning("Open a project to copy shaders into.");
            return null;
        }
        var folder = Path.Combine(root, "Assets", "Shaders");
        Directory.CreateDirectory(folder);
        var name = $"My {shader.Name}";
        var path = Path.Combine(folder, name + Shaders.Extension);
        for (var n = 2; File.Exists(path); n++) path = Path.Combine(folder, $"{name} {n}{Shaders.Extension}");
        var fileName = Path.GetFileNameWithoutExtension(path);
        File.WriteAllText(path, source.Replace($"shader \"{shader.Name}\"", $"shader \"{fileName}\"", StringComparison.Ordinal) + "\n");
        Log.Info($"Copied the {shader.Name} shader to {Path.GetRelativePath(root, path)}.");
        return Path.GetRelativePath(root, path).Replace('\\', '/');
    }

    // ---------------------------------------------------------------- textures

    /// <summary>A texture setting: a slot to drop an image on (× clears it), then its tiling and offset.</summary>
    static void DrawTexture(Gui gui, IEditorContext editor, IShaderSettings settings, ShaderProperty property, MemberEditor members)
    {
        using var id = gui.Id($"texture:{property.Name}");
        var path = settings.Textures.GetValueOrDefault(property.Name);
        var result = gui.Slot(ReflectionInspector.Pretty(property.Name), path is null ? null : Path.GetFileName(path),
            AssetSlots.Image(editor, path, hint: property.Tooltip ?? "Drag a PNG, JPEG or TGA from the Project panel onto this slot"));
        if (result.Chosen is { } file) SetTexture(editor, settings, property.Name, file);
        else if (result.Cleared) SetTexture(editor, settings, property.Name, null);
        if (result.Reveal) AssetSlots.Reveal(editor, path);
        if (path is null || Textures.Load(path) is null) return;
        members.Draw(gui, editor, settings, TextureVector(property, offset: false));
        members.Draw(gui, editor, settings, TextureVector(property, offset: true));
    }

    static void SetTexture(IEditorContext editor, IShaderSettings settings, string name, string? path)
    {
        var before = settings.Textures.GetValueOrDefault(name);
        void Apply(string? value)
        {
            if (value is null) settings.Textures.Remove(name);
            else settings.Textures[name] = value;
            editor.Scenes.MarkDirty();
        }
        editor.Undo.Execute(path is null ? "Clear Texture" : "Set Texture", () => Apply(path), () => Apply(before));
    }

    /// <summary>A texture's tiling (how many times it repeats) or offset, as an editable 2D value.</summary>
    static InspectorMember TextureVector(ShaderProperty property, bool offset)
    {
        var member = typeof(IShaderSettings).GetProperty(nameof(IShaderSettings.Properties))!;
        return new InspectorMember(property.Name + (offset ? "Offset" : "Tiling"), typeof(Vector2), member, true)
        {
            Label = offset ? "Offset" : "Tiling",
            Getter = t => { var v = ((IShaderSettings)t).Value(property); return offset ? new Vector2(v.Z, v.W) : new Vector2(v.X, v.Y); },
            Setter = (t, v) =>
            {
                var settings = (IShaderSettings)t;
                var (current, value) = (settings.Value(property), (Vector2)v!);
                Store(settings, property, offset ? current with { Z = value.X, W = value.Y } : current with { X = value.X, Y = value.Y });
            },
        };
    }

    // ---------------------------------------------------------------- settings as inspector members

    /// <summary>A shader setting as something the member editor can draw, edit and undo (on any <see cref="IShaderSettings"/>).</summary>
    static InspectorMember MemberFor(ShaderProperty property)
    {
        var member = typeof(IShaderSettings).GetProperty(nameof(IShaderSettings.Properties))!;
        var label = ReflectionInspector.Pretty(property.Name);
        return property.Kind switch
        {
            ShaderPropertyKind.Float => new InspectorMember(property.Name, typeof(float), member, true)
            {
                Label = label,
                Getter = t => ((IShaderSettings)t).Value(property).X,
                Setter = (t, v) => Store((IShaderSettings)t, property, new Vector4((float)v!, 0, 0, 0)),
            },
            ShaderPropertyKind.Toggle => new InspectorMember(property.Name, typeof(bool), member, true)
            {
                Label = label,
                Getter = t => ((IShaderSettings)t).Value(property).X > 0.5f,
                Setter = (t, v) => Store((IShaderSettings)t, property, new Vector4((bool)v! ? 1 : 0, 0, 0, 0)),
            },
            ShaderPropertyKind.Color => new InspectorMember(property.Name, typeof(Vector4), member, true)
            {
                Label = label,
                Getter = t => ((IShaderSettings)t).Value(property),
                Setter = (t, v) => Store((IShaderSettings)t, property, (Vector4)v!),
            },
            _ => new InspectorMember(property.Name, typeof(Vector3), member, true)
            {
                Label = label,
                Getter = t => { var v = ((IShaderSettings)t).Value(property); return new Vector3(v.X, v.Y, v.Z); },
                Setter = (t, v) =>
                {
                    var settings = (IShaderSettings)t;
                    Store(settings, property, new Vector4((Vector3)v!, settings.Value(property).W));
                },
            },
        };
    }

    /// <summary>Stores a setting; setting it back to the shader's default forgets it, so scenes only list what was changed.</summary>
    static void Store(IShaderSettings settings, ShaderProperty property, Vector4 value)
    {
        if (value == property.Default) settings.Reset(property.Name);
        else settings.Set(property.Name, value, property.Kind);
    }
}
