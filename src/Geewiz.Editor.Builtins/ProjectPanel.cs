using System.Diagnostics;
using System.Numerics;
using Geewiz.Core;
namespace Geewiz.Editor.Builtins;

/// <summary>Folder listings, re-read at most once per <paramref name="maxAge"/> per folder.</summary>
public sealed class DirectoryCache(TimeSpan maxAge)
{
    // Only version control, OS clutter and build output are hidden; settings and dotfiles are part of the project.
    static readonly HashSet<string> Hidden = new(StringComparer.OrdinalIgnoreCase) { ".git", ".svn", ".hg", ".DS_Store", "Thumbs.db", "bin", "obj", ".vs", ".idea" };

    readonly Dictionary<string, (DateTime ReadAt, string[] Folders, string[] Files)> _listings = [];

    public IReadOnlyList<string> Folders(string directory) => Get(directory).Folders;

    /// <summary>Forgets every listing (after this editor moved files, so they show at once).</summary>
    public void Invalidate() => _listings.Clear();
    public IReadOnlyList<string> Files(string directory) => Get(directory).Files;

    (DateTime, string[] Folders, string[] Files) Get(string directory)
    {
        var now = DateTime.UtcNow;
        if (_listings.TryGetValue(directory, out var cached) && now - cached.ReadAt < maxAge) return cached;

        string[] folders = [], files = [];
        try
        {
            folders = [.. Directory.EnumerateDirectories(directory).Where(Visible).Order(StringComparer.OrdinalIgnoreCase)];
            files = [.. Directory.EnumerateFiles(directory).Where(Visible).Order(StringComparer.OrdinalIgnoreCase)];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Deleted or unreadable since the parent was listed: show it as empty.
        }

        return _listings[directory] = (now, folders, files);
    }

    static bool Visible(string path)
    {
        var name = Path.GetFileName(path);
        return !Hidden.Contains(name) && !name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) && !AssetDatabase.IsMeta(name);
    }
}

/// <summary>A file or folder in the project, as put in the selection by the Project panel.</summary>
public sealed class ProjectItem(string path) : IInspectable, IEquatable<ProjectItem>
{
    static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".txt", ".md", ".json", ".xml", ".csproj", ".yaml", ".yml", ".ini", ".shader", ".glsl", ".hlsl", ".scene", ".layout", ".prefab", ".preset", ".terrainstyle", ".htn", ".dialogue", ".universe", ".animator",
    };

    public string Path { get; } = path;
    public bool IsFolder => Directory.Exists(Path);
    public bool IsText => TextExtensions.Contains(System.IO.Path.GetExtension(Path));
    public bool IsScene => Path.EndsWith(SceneFile.Extension, StringComparison.OrdinalIgnoreCase);

    AssetDatabase? _assets;
    AssetRecord? _asset;
    long _assetReadAt;

    /// <summary>A model file: what's in it, and how to use it.</summary>
    void DrawModel(Gui gui, IEditorContext editor)
    {
        gui.LabeledValue("Kind", "3D model");
        if (Models.Load(Path) is not { } model)
        {
            gui.Text(Models.ErrorOf(Path) ?? "Couldn't read it.", TextTone.Error);
            return;
        }
        var bounds = model.Combined.Bounds;
        gui.LabeledValue("Triangles", model.TriangleCount.ToString("N0"));
        gui.LabeledValue("Size", $"{bounds.Size.X:0.##} × {bounds.Size.Y:0.##} × {bounds.Size.Z:0.##} m");
        gui.LabeledValue("Parts", string.Join(", ", model.Parts.Where(p => p.Mesh is not null).Select(p => p.Name).Take(12)) +
            (model.Parts.Count(p => p.Mesh is not null) > 12 ? ", ..." : ""));
        if (model.Skins.Count > 0)
            gui.LabeledValue("Skeleton", $"{model.Skins.Sum(s => s.Joints.Length)} bones");
        if (model.Clips.Count > 0)
        {
            gui.LabeledValue("Animations", $"{model.Clips.Count}");
            foreach (var clip in model.Clips.Take(24)) gui.Text($"{clip.Name} · {clip.Duration:0.0#} s", TextTone.Muted);
        }
        if (gui.Button("Place in Scene") && editor.Project.Root is { } root)
            PrefabCommands.PlaceModel(editor, System.IO.Path.GetRelativePath(root, Path).Replace('\\', '/'));
        gui.Paragraph("Drag it into the Hierarchy or Scene view to place it, or onto a MeshRenderer's Model slot to draw it there. " +
            "Read in metres with Y up. A model with a skeleton or animations is placed as one object with an Animator.", TextTone.Muted);
    }

    // The text each data asset's file had when the Inspector last wrote or read it, to tell edits from no change.
    static readonly Dictionary<string, string> AssetText = new(StringComparer.Ordinal);
    static readonly MemberEditor AssetMembers = new();

    /// <summary>A data asset file: its class, and its fields to edit (saved to the file as they change).</summary>
    void DrawDataAsset(Gui gui, IEditorContext editor)
    {
        gui.Space();
        if (editor.Project.Root is not { } root) return;
        var relative = System.IO.Path.GetRelativePath(root, Path).Replace('\\', '/');
        if (DataAssets.Refresh(relative)) AssetText.Remove(relative); // changed from outside: what's shown is the new file
        if (DataAssets.Load(relative) is not { } asset)
        {
            var typeName = DataAssets.TypeNameOf(relative);
            gui.LabeledValue("Kind", typeName is null ? "Data asset" : $"Data asset · {typeName}");
            gui.Text(typeName is null
                ? "The file isn't a data asset (it should say {\"type\": ...})."
                : $"There's no class called {typeName} (is its script saved and compiled?).", TextTone.Error);
            return;
        }

        gui.LabeledValue("Kind", $"Data asset · {asset.GetType().Name}");
        if (!AssetText.TryGetValue(relative, out var before)) AssetText[relative] = before = DataAssets.Serialize(asset);
        // How a card looks and what map a plan gives, over the fields that change them.
        if (asset is CardInfo card) CardInspectors.DrawInfo(gui, editor, card, relative);
        if (asset is RunMap map) CardInspectors.DrawMap(gui, map);
        AssetMembers.DrawAll(gui, editor, asset);
        if (asset is SpriteSheet sheet) FlatInspectors.DrawSheet(gui, sheet);
        if (asset is CardDeck deck) CardInspectors.DrawDeck(gui, deck);
        if (asset is CardStatus status) CardInspectors.DrawStatus(gui, status);

        // Saved as it changes, by the same rule as the rest of the Inspector: no Save button.
        var after = DataAssets.Serialize(asset);
        if (after != before)
        {
            if (DataAssets.Save(asset, relative, out var error)) AssetText[relative] = after;
            else Log.Error($"Couldn't save {relative}: {error}");
        }
        gui.Space();
        if (gui.Button("Edit as Text")) editor.Project.OpenInCodeEditor(Path);
    }

    public void OnInspectorGui(Gui gui, IEditorContext editor)
    {
        gui.Heading(System.IO.Path.GetFileName(Path));
        gui.LabeledValue("Path", Path);

        if (IsFolder)
        {
            gui.LabeledValue("Kind", "Folder");
        }
        else if (File.Exists(Path))
        {
            var info = new FileInfo(Path);
            gui.LabeledValue("Size", FormatSize(info.Length));
            gui.LabeledValue("Modified", info.LastWriteTime.ToString("yyyy-MM-dd HH:mm"));
            DrawAssetInfo(gui, editor);
            if (Models.IsModel(Path)) DrawModel(gui, editor);
            if (AudioClips.IsAudio(Path) && editor.Project.Root is { } audioRoot)
            {
                var clipPath = System.IO.Path.GetRelativePath(audioRoot, Path).Replace('\\', '/');
                gui.LabeledValue("Kind", "Sound");
                if (AudioClips.Load(clipPath) is { } clip)
                {
                    gui.LabeledValue("Length", $"{clip.Duration:0.0#} s");
                    gui.LabeledValue("Format", $"{(clip.Channels == 1 ? "Mono" : "Stereo")}, {clip.SampleRate / 1000f:0.#} kHz");
                    AudioPreview.Draw(gui, clipPath);
                }
                else gui.Text(AudioClips.ErrorOf(clipPath) ?? "Couldn't read it.", TextTone.Error);
                gui.Paragraph("Drag it onto an Audio Source's Clip slot, or play it from a script: Audio.PlayOneShot(\"" + clipPath + "\").", TextTone.Muted);
            }
            if (Textures.IsImage(Path))
            {
                gui.LabeledValue("Kind", "Image");
                if (Textures.Load(Path) is { } texture)
                    gui.LabeledValue("Size", $"{texture.Width} × {texture.Height} pixels{(texture.HasAlpha ? ", with transparency" : "")}");
                else gui.Text(Textures.ErrorOf(Path) ?? "Couldn't read it.", TextTone.Error);
                gui.Paragraph("Drag it onto a shader's texture slot (in a MeshRenderer's shader settings) to paint an object with it.", TextTone.Muted);
            }
        }
        else
        {
            gui.Text("This file no longer exists.", TextTone.Warning);
            return;
        }

        gui.Space();
        if (Path.EndsWith(Prefabs.Extension, StringComparison.OrdinalIgnoreCase) && editor.Project.Root is { } projectRoot)
        {
            gui.Paragraph("A prefab: drag it into the Hierarchy or Scene view to place a copy. Changes to it reach every copy, except what a copy changed itself.", TextTone.Muted);
            if (gui.Button("Open Prefab")) PrefabCommands.Open(editor, System.IO.Path.GetRelativePath(projectRoot, Path).Replace('\\', '/'));
            gui.Tooltip("Edit the prefab by itself (or double-click it); saving it updates every copy");
            gui.SameLine();
            if (gui.Button("Place in Scene")) PrefabCommands.Place(editor, System.IO.Path.GetRelativePath(projectRoot, Path).Replace('\\', '/'), position: SceneViewPanel.Pivot);
            gui.SameLine();
        }
        if (IsScene && editor.Project.Root is { } root && gui.Button("Open Scene"))
            editor.Scenes.OpenWithProgress(System.IO.Path.GetRelativePath(root, Path).Replace('\\', '/'));
        if (IsScene) gui.SameLine();
        if (gui.Button("Show in Finder")) editor.Project.Reveal(Path);

        if (!IsFolder && File.Exists(Path) && editor.Project.Root is { } usedRoot && IsInAssets(usedRoot)) DrawUsedBy(gui, editor, usedRoot);
        if (!IsFolder && DataAssets.IsAsset(Path) && File.Exists(Path)) DrawDataAsset(gui, editor);
        if (!IsFolder && IsText) DrawEditor(gui, editor);
    }

    void DrawAssetInfo(Gui gui, IEditorContext editor)
    {
        if (editor.Project.Root is not { } root || !IsInAssets(root)) return;
        if (_assets is null || Stopwatch.GetElapsedTime(_assetReadAt).TotalSeconds >= 2)
        {
            _assets = new AssetDatabase(root);
            _assets.Refresh();
            _asset = _assets.Find(System.IO.Path.GetRelativePath(root, Path).Replace('\\', '/'));
            _assetReadAt = Stopwatch.GetTimestamp();
        }
        if (_asset is not { } asset) return;

        gui.LabeledValue("Asset ID", asset.Id.ToString("N"));
        gui.LabeledValue("Importer", asset.Importer);
        if (new AssetPipeline(_assets!).ArtifactOf(asset.Id) is { } artifact) gui.LabeledValue("Artifact", artifact);
        if (gui.Button("Copy Asset ID")) gui.SetClipboard(asset.Id.ToString("N"));
        gui.SameLine();
        if (gui.Button("Reimport"))
        {
            var result = new AssetPipeline(_assets!).Import(asset.Id, force: true);
            if (result.Status == AssetImportStatus.Failed) Log.Error($"Couldn't reimport {asset.Path}: {result.Error}");
            else Log.Info($"Reimported {asset.Path}.");
        }

        if (asset.Dependencies.Count > 0 && gui.Section("Dependencies##assetDependencies", defaultOpen: false))
            foreach (var dependency in _assets!.DependenciesOf(asset.Id))
                if (gui.Button($"{dependency.Path}##dependency:{dependency.Id}"))
                    editor.Selection.Select(new ProjectItem(System.IO.Path.Combine(root, dependency.Path)));
    }

    bool IsInAssets(string root) => System.IO.Path.GetRelativePath(root, Path).Replace('\\', '/').StartsWith("Assets/", StringComparison.Ordinal);

    /// <summary>What refers to this file. A closed section that reads nothing while it is closed.</summary>
    void DrawUsedBy(Gui gui, IEditorContext editor, string root)
    {
        if (!gui.Section("Used By##usedBy", defaultOpen: false)) return;
        var relative = System.IO.Path.GetRelativePath(root, Path).Replace('\\', '/');
        var uses = AssetUsage.UsedBy(root, relative);
        if (uses.Count == 0)
        {
            gui.Text("Nothing in the project refers to it.", TextTone.Muted);
            return;
        }
        foreach (var use in uses)
        {
            if (gui.Button($"{use.File}  ({use.Count})##use:{use.File}")) editor.Selection.Select(new ProjectItem(System.IO.Path.Combine(root, use.File)));
        }
    }

    /// <summary>Text files are edited right here; the same document is shared with the Code window.</summary>
    void DrawEditor(Gui gui, IEditorContext editor)
    {
        if (CodeDocuments.Get(Path) is not { } document) return;
        gui.Separator();

        using (gui.Disabled(!document.IsDirty))
        {
            if (gui.Button("Save")) CodeDocuments.Save(document);
            gui.Tooltip("Cmd/Ctrl+S while editing. Saved scripts recompile and reload on their own.");
            gui.SameLine();
            if (gui.Button("Revert")) document.Revert();
        }
        gui.SameLine();
        if (gui.Button("Open in Code Window")) CodePanel.Open(editor, Path, document.Cursor.Line + 1, document.Cursor.Column + 1);
        gui.SameLine();
        if (gui.Button("Open Externally")) editor.Project.OpenInExternalEditor(Path, document.Cursor.Line + 1, document.Cursor.Column + 1);
        if (document.IsDirty)
        {
            gui.SameLine();
            gui.Text("•  unsaved", TextTone.Warning);
        }

        gui.CodeEditor("##inspector-code", document, new System.Numerics.Vector2(0, MathF.Max(240, gui.AvailableSize.Y)), () => CodeDocuments.Save(document));
    }

    public static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} bytes",
        < 1024 * 1024 => $"{bytes / 1024.0:F1} KB",
        _ => $"{bytes / (1024.0 * 1024):F1} MB",
    };

    public bool Equals(ProjectItem? other) => other is not null && other.Path == Path;
    public override bool Equals(object? obj) => Equals(obj as ProjectItem);
    public override int GetHashCode() => Path.GetHashCode();
    public override string ToString() => System.IO.Path.GetFileName(Path);
}

/// <summary>
/// The project: a folder tree on the left (the project folder, with Assets first and the engine's Built in
/// things beside it) and the selected folder's contents on the right. Click to select and inspect;
/// double-click a folder to go into it, a scene to open it, a script to edit it. Files and built-in
/// shaders, components and scripts can be dragged onto the Inspector and Hierarchy.
/// </summary>
[Panel("Project", Id = "geewiz.project", Zone = DockZone.Bottom, OpenByDefault = true, MenuOrder = 13)]
public sealed class ProjectPanel : EditorPanel
{
    /// <summary>Drag-and-drop kind for project files and folders (payload: the project-relative path, with /).</summary>
    public const string FileDragKind = "geewiz.file";

    const float TileSize = 72;
    int _tileIndex, _tileColumns = 1;

    string _search = "";
    string? _renaming;        // the file or folder being renamed
    string _renameText = "";
    bool _focusRename;
    (string Key, DateTime At, List<string> Results)? _searchCache;

    /// <summary>Ids of the virtual Built in folder and its subfolders (not on disk).</summary>
    public const string BuiltIn = "builtin:", BuiltInComponents = "builtin:Components", BuiltInScripts = "builtin:Scripts", BuiltInShaders = "builtin:Shaders", BuiltInPresets = "builtin:Presets", BuiltInStyles = "builtin:Terrain Styles";
    static readonly string[] BuiltInFolders = [BuiltInComponents, BuiltInScripts, BuiltInShaders, BuiltInPresets, BuiltInStyles];

    readonly DirectoryCache _cache = new(TimeSpan.FromSeconds(1));
    readonly HashSet<string> _revealInTree = []; // tree nodes to open so the shown folder is visible

    [Persist] string? _selectedPath;
    [Persist] string? _folder;

    protected override void OnOpen()
    {
        // Restore the selection after a reload or restart.
        if (_selectedPath is not null && (File.Exists(_selectedPath) || Directory.Exists(_selectedPath)))
            Editor.Selection.Select(new ProjectItem(_selectedPath));
    }

    protected override void OnGui(Gui gui)
    {
        if (Editor.Project.Root is not { } root)
        {
            gui.Paragraph("No project is open. Open one from Window > Scripts.", TextTone.Muted);
            return;
        }

        // Keep the highlight in sync when something else changes the selection.
        if (Editor.Selection.Active is not (ProjectItem or BuiltInItem)) _selectedPath = null;
        if (_folder is null || !(IsBuiltIn(_folder) || Directory.Exists(_folder)) || !(IsBuiltIn(_folder) || IsUnder(_folder, root)))
            _folder = Path.Combine(root, "Assets") is var assets && Directory.Exists(assets) ? assets : root;

        var project = Editor.Project;
        project.ImportFolder = IsBuiltIn(_folder) ? null : _folder; // files dragged in from Finder land here
        var where = project.IsArchive ? Path.GetFileName(project.Location) : "folder";
        gui.Text(project.HasUnsavedChanges ? $"{where} · not saved" : where!, project.HasUnsavedChanges ? TextTone.Warning : TextTone.Muted);
        gui.Tooltip(project.Location ?? root);

        HandleKeys(gui, root);

        var size = gui.AvailableSize;
        if (size.X >= 480)
        {
            // Side by side, with a draggable divider.
            using var split = gui.Table("##projectSplit", 2, resizable: true);
            gui.NextCell();
            using (gui.ScrollArea("##tree")) DrawTree(gui, root);
            gui.NextCell();
            DrawFiles(gui, root);
        }
        else
        {
            // Narrow (docked at the side): tree above, files below.
            using (gui.ScrollArea("##tree", MathF.Max(80, size.Y * 0.4f))) DrawTree(gui, root);
            gui.Separator();
            DrawFiles(gui, root);
        }
    }

    static bool IsBuiltIn(string id) => id.StartsWith(BuiltIn, StringComparison.Ordinal);

    static bool IsUnder(string path, string folder) =>
        path == folder || path.StartsWith(folder.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.Ordinal);

    // ---------------------------------------------------------------- tree (folders only)

    void DrawTree(Gui gui, string root)
    {
        var name = Editor.Project.Name ?? Path.GetFileName(root);
        if (!TreeFolder(gui, root, name, defaultOpen: true, hasChildren: true)) return;

        // Assets first, then the engine's Built in things beside it, then the project's other folders.
        var folders = _cache.Folders(root);
        foreach (var assets in folders.Where(f => Path.GetFileName(f) == "Assets")) DrawFolder(gui, assets, defaultOpen: true);

        if (TreeFolder(gui, BuiltIn, "Built in", defaultOpen: false, hasChildren: true))
        {
            foreach (var folder in BuiltInFolders) TreeFolder(gui, folder, folder[BuiltIn.Length..], defaultOpen: false, hasChildren: false);
            gui.TreePop();
        }
        gui.Tooltip("Shaders, components and scripts every project has");

        foreach (var folder in folders.Where(f => Path.GetFileName(f) != "Assets")) DrawFolder(gui, folder, defaultOpen: false);
        gui.TreePop();
    }

    void DrawFolder(Gui gui, string folder, bool defaultOpen)
    {
        var name = Path.GetFileName(folder);
        var label = name == "Library" && Path.GetDirectoryName(folder) == Editor.Project.Root ? "Library  (cache)" : name;
        var subfolders = _cache.Folders(folder);
        if (!TreeFolder(gui, folder, label, defaultOpen, subfolders.Count > 0)) return;
        foreach (var sub in subfolders) DrawFolder(gui, sub, defaultOpen: false);
        gui.TreePop();
    }

    /// <summary>One folder in the tree; clicking shows it in the file view. Returns whether it's open (then call TreePop).</summary>
    bool TreeFolder(Gui gui, string id, string label, bool defaultOpen, bool hasChildren)
    {
        if (_revealInTree.Remove(id)) gui.SetNextOpen(true);
        if (ColourOf(id) is { } colour) gui.RowTint(colour.Color, colour.Own ? 0.55f : 0.16f);
        var open = gui.TreeNode($"{label}##tree:{id}", defaultOpen, selected: _folder == id, leaf: !hasChildren);
        if (!IsBuiltIn(id))
        {
            AcceptMove(gui, id);
            FolderMenu(gui, id, $"tree:{id}");
        }
        if (gui.ItemClicked)
        {
            _folder = id;
            Select(id);
        }
        if (!hasChildren && open) { gui.TreePop(); return false; }
        return open;
    }

    // ---------------------------------------------------------------- file view

    void DrawFiles(Gui gui, string root)
    {
        var folder = _folder!;
        DrawBreadcrumb(gui, root, folder);
        gui.NextItemWidth(-1);
        gui.SearchField("##search", ref _search, IsBuiltIn(folder) ? "Search built-in things" : $"Search {Path.GetFileName(folder)}");
        if (_renaming is not null) DrawRename(gui);

        using (gui.ScrollArea("##files")) DrawFolderContents(gui, root, folder);
        // Dropped on empty space: into the folder being shown.
        if (!IsBuiltIn(folder)) AcceptMove(gui, folder);
    }

    void DrawFolderContents(Gui gui, string root, string folder)
    {
        _tileIndex = 0;
        _tileColumns = Math.Max(1, (int)((gui.AvailableWidth + 8) / (TileSize + 8)));

        if (IsBuiltIn(folder))
        {
            DrawBuiltInFolder(gui, folder);
            return;
        }

        if (gui.ContextMenu("##filesBackground", background: true))
        {
            CreateMenuItems(gui, folder);
            if (gui.MenuItem("Show in Finder")) Editor.Project.Reveal(folder);
            gui.EndContextMenu();
        }

        if (_search.Trim().Length > 0)
        {
            DrawSearchResults(gui, root, folder);
            return;
        }

        var any = false;
        if (folder == root)
        {
            // The project folder: Built in sits beside Assets here too.
            foreach (var assets in _cache.Folders(root).Where(f => Path.GetFileName(f) == "Assets")) { FolderTile(gui, root, assets); any = true; }
            FolderTile(gui, root, BuiltIn, "Built in");
            foreach (var sub in _cache.Folders(root).Where(f => Path.GetFileName(f) != "Assets")) { FolderTile(gui, root, sub); any = true; }
        }
        else
        {
            foreach (var sub in _cache.Folders(folder)) { FolderTile(gui, root, sub); any = true; }
        }
        foreach (var file in _cache.Files(folder)) { FileTile(gui, root, file); any = true; }
        if (!any && folder != root) gui.Text("This folder is empty. Drag files here from other folders.", TextTone.Muted);
    }

    /// <summary>Starts the next tile: on the same row until the row is full.</summary>
    void NextTile(Gui gui)
    {
        if (_tileIndex++ % _tileColumns != 0) gui.SameLine();
    }

    void FolderTile(Gui gui, string root, string id, string? label = null)
    {
        label ??= Path.GetFileName(id);
        NextTile(gui);
        gui.Tile($"{label}##file:{id}", FolderIcon(id), _selectedPath == id, TileSize);
        var topLevel = !IsBuiltIn(id) && Path.GetDirectoryName(id) == root; // Assets, ProjectSettings... stay put
        if (!IsBuiltIn(id) && !topLevel) gui.DragSource(FileDragKind, Relative(root, id), label);
        if (!IsBuiltIn(id))
        {
            AcceptMove(gui, id);
            if (!topLevel) FolderMenu(gui, id, $"file:{id}");
        }
        if (gui.ItemClicked) Select(id);
        if (gui.ItemDoubleClicked) Navigate(id);
    }

    /// <summary>The colour of a folder on disk (not of the project's own), if it or one above it has one.</summary>
    (Vector4 Color, bool Own)? ColourOf(string id) =>
        IsBuiltIn(id) || Editor.Project.Root is not { } root || id == root ? null : ProjectColours.Of(root).OfFolder(Relative(root, id));

    Icon FolderIcon(string id) => IsBuiltIn(id) ? Icons.BuiltInFolder : ColourOf(id) is not { } colour ? Icons.Folder
        : Icons.Folder with { Color = colour.Own ? colour.Color : Vector4.Lerp(colour.Color, new(0.74f, 0.75f, 0.78f, 1), 0.45f) };      // paler inside a coloured one

    /// <summary>The part of a folder's menu about colours.</summary>
    void ColourMenu(Gui gui, string root, string folder)
    {
        if (folder == root) return;
        var (relative, name) = (Relative(root, folder), Path.GetFileName(folder));
        var colours = ProjectColours.Of(root);
        if (Palette.PickInMenu(gui, "##folderColour", colours.Folders.GetValueOrDefault(relative), out var picked, out var merge))
            ProjectColours.Change(Editor, "Colour Folder", c => { if (picked is null) c.Folders.Remove(relative); else c.Folders[relative] = picked; }, merge);
        if (!gui.Menu($"Colour Every Folder Called {name}")) return;
        if (Palette.Pick(gui, "##nameColour", colours.FolderNames.GetValueOrDefault(name), out var all))
            ProjectColours.Change(Editor, "Colour Folders", c => { if (all is null) c.FolderNames.Remove(name); else c.FolderNames[name] = all; });
        gui.EndMenu();
    }

    void FileTile(Gui gui, string root, string file)
    {
        var relative = Relative(root, file);
        NextTile(gui);
        var icon = relative.EndsWith(SceneFile.Extension, StringComparison.OrdinalIgnoreCase)
            ? Icons.ForScene(ProjectScenes.List(Editor).FirstOrDefault(scene => scene.Path == relative)?.Kind ?? SceneKind.World)
            : Icons.For(relative);
        gui.Tile($"{Path.GetFileName(file)}##file:{file}", icon, _selectedPath == file, TileSize);
        gui.DragSource(FileDragKind, relative, Path.GetFileName(file));
        if (gui.ContextMenu($"##menu:{file}"))
        {
            Select(file);
            if (gui.MenuItem("Open")) OpenFile(root, file);
            ItemMenuItems(gui, root, file);
            gui.EndContextMenu();
        }
        if (gui.ItemClicked) Select(file);
        if (gui.ItemDoubleClicked) OpenFile(root, file);
    }

    // ---------------------------------------------------------------- menus and file operations

    /// <summary>The right-click menu of a folder (in the tree or the icon view).</summary>
    void FolderMenu(Gui gui, string folder, string id)
    {
        if (!gui.ContextMenu($"##menu:{id}")) return;
        Select(folder);
        var root = Editor.Project.Root!;
        ColourMenu(gui, root, folder);
        if (gui.MenuItem("Open")) Navigate(folder);
        CreateMenuItems(gui, folder);
        if (folder != root && Path.GetDirectoryName(folder) != root) ItemMenuItems(gui, root, folder);
        else if (gui.MenuItem("Show in Finder")) Editor.Project.Reveal(folder);
        gui.EndContextMenu();
    }

    void CreateMenuItems(Gui gui, string folder)
    {
        if (gui.MenuItem("New Folder")) Created(ProjectFiles.NewFolder(folder), rename: true);
        if (gui.MenuItem("New Script")) Created(ProjectFiles.NewGameScript(folder), rename: true);
        if (gui.MenuItem("New Visual Script")) Created(ProjectFiles.NewGraph(folder), rename: true);
        if (gui.MenuItem("New Shader")) Created(ProjectFiles.NewShader(folder), rename: true);
        if (gui.MenuItem("New Shader Graph")) Created(ProjectFiles.NewShaderGraph(folder), rename: true);
        if (gui.MenuItem("New Animation Clip")) Created(ProjectFiles.NewClip(folder), rename: true);
        if (gui.MenuItem("New Animator Controller")) Created(ProjectFiles.NewAnimator(folder), rename: true);
        var dataTypes = ScriptTypes.DataTypes.OrderBy(t => t.Name, StringComparer.Ordinal).ToList();
        if (dataTypes.Count == 0) gui.MenuItem("New Data Asset (no class extends DataAsset yet)", enabled: false);
        else if (gui.Menu("New Data Asset"))
        {
            foreach (var type in dataTypes)
                if (gui.MenuItem(type.Name)) Created(ProjectFiles.NewDataAsset(folder, type), rename: true);
            gui.EndMenu();
        }
        if (gui.MenuItem("New AI Domain")) Created(ProjectFiles.NewDomain(folder), rename: true);
        if (gui.MenuItem("New Dialogue")) Created(ProjectFiles.NewDialogue(folder), rename: true);
        if (gui.MenuItem("New Scene")) Created(ProjectFiles.NewScene(folder), rename: true);
    }

    void ItemMenuItems(Gui gui, string root, string path)
    {
        if (gui.MenuItem("Rename", shortcut: "F2")) StartRename(path);
        if (gui.MenuItem("Duplicate")) Created(ProjectFiles.Duplicate(root, path), rename: false);
        if (gui.MenuItem("Move to Trash", shortcut: "Delete")) TrashSelected(path);
        if (gui.MenuItem("Show in Finder")) Editor.Project.Reveal(path);
        // The project path is what scripts and scene files use to name an asset ("Assets/Textures/Stone.png").
        if (gui.MenuItem("Copy Path"))
        {
            var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            gui.SetClipboard(relative);
            Log.Info($"Copied {relative}");
        }
    }

    /// <summary>Shows a new file or folder selected (and, for new ones, ready to name).</summary>
    void Created(string path, bool rename)
    {
        _cache.Invalidate();
        _search = "";
        Select(path);
        if (rename) StartRename(path);
    }

    void StartRename(string path)
    {
        _renaming = path;
        _renameText = ProjectFiles.EditableName(path);
        _focusRename = true;
    }

    void DrawRename(Gui gui)
    {
        var path = _renaming!;
        if (!File.Exists(path) && !Directory.Exists(path)) { _renaming = null; return; }
        gui.FieldLabel($"Rename {Path.GetFileName(path)} to");
        gui.SameLine();
        if (_focusRename) { gui.FocusNext(); _focusRename = false; }
        gui.NextItemWidth(220);
        gui.TextField("##rename", ref _renameText, 128);
        var enter = gui.KeyPressed("Enter");
        var escape = gui.KeyPressed("Escape");
        gui.SameLine();
        var apply = gui.Button("Rename") || enter;
        gui.SameLine();
        if (gui.Button("Cancel") || escape) { _renaming = null; return; }
        if (ProjectFiles.CheckName(Editor.Project.Root!, path, _renameText) is { } problem && _renameText.Trim() != ProjectFiles.EditableName(path))
            gui.Text(problem, TextTone.Warning);
        if (!apply) return;

        var renamed = ProjectFiles.Rename(Editor, path, _renameText);
        if (renamed is null) return; // keep the field open to fix the name
        _renaming = null;
        _cache.Invalidate();
        if (_folder is { } shown && IsUnder(shown, path)) _folder = renamed + shown[path.Length..];
        Select(renamed);
    }

    void TrashSelected(string path)
    {
        var root = Editor.Project.Root!;
        if (path == root || Path.GetDirectoryName(path) == root)
        {
            Log.Warning($"{Path.GetFileName(path)} is part of every project and can't be deleted here.");
            return;
        }
        if (!ProjectFiles.Trash(path)) return;
        Log.Info($"Moved {Relative(root, path)} to the Trash.");
        _cache.Invalidate();
        if (_folder is { } shown && IsUnder(shown, path)) _folder = Path.GetDirectoryName(path);
        _selectedPath = null;
        Editor.Selection.Select((object?)null);
    }

    /// <summary>F2 renames the selected file or folder; Delete (or Cmd+Backspace) moves it to the Trash.</summary>
    void HandleKeys(Gui gui, string root)
    {
        if (!IsFocused || _renaming is not null || _selectedPath is not { } selected || IsBuiltIn(selected)) return;
        if (!File.Exists(selected) && !Directory.Exists(selected)) return;
        var topLevel = selected == root || Path.GetDirectoryName(selected) == root;
        if (gui.KeyPressed("F2") && !topLevel) StartRename(selected);
        else if (gui.KeyPressed("Delete") || (gui.KeyPressed("Backspace") && gui.Modifiers.HasFlag(KeyModifiers.Primary))) TrashSelected(selected);
    }

    /// <summary>Everything under <paramref name="folder"/> whose name contains the search text.</summary>
    void DrawSearchResults(Gui gui, string root, string folder)
    {
        var search = _search.Trim();
        var key = $"{folder}|{search}";
        if (_searchCache is not { } cache || cache.Key != key || DateTime.UtcNow - cache.At > TimeSpan.FromSeconds(1))
        {
            List<string> results = [];
            try
            {
                results = [.. Directory.EnumerateFileSystemEntries(folder, "*", SearchOption.AllDirectories)
                    .Where(p => !Relative(folder, p).Split('/').Any(part => part is "bin" or "obj" or ".git" || part.StartsWith('.')))
                    .Where(p => Path.GetFileName(p).Contains(search, StringComparison.OrdinalIgnoreCase))
                    .Order(StringComparer.OrdinalIgnoreCase)
                    .Take(500)];
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            _searchCache = cache = (key, DateTime.UtcNow, results);
        }
        if (cache.Results.Count == 0) gui.Text($"Nothing called \"{search}\" in {Path.GetFileName(folder)}.", TextTone.Muted);
        foreach (var path in cache.Results)
        {
            if (Directory.Exists(path)) FolderTile(gui, root, path);
            else FileTile(gui, root, path);
        }
    }

    static string Relative(string root, string path) => Path.GetRelativePath(root, path).Replace('\\', '/');

    // ---------------------------------------------------------------- moving

    /// <summary>
    /// Lets the previous item (a folder) take files and folders dropped on it (moving them there), and objects
    /// dragged from the Hierarchy (saving them there as prefabs).
    /// </summary>
    void AcceptMove(Gui gui, string folder)
    {
        if (gui.DropTarget(FileDragKind) is { } relative) Move(relative, folder);
        if (PrefabCommands.DroppedEntity(gui, Editor) is { } entity && PrefabCommands.Create(Editor, entity, folder) is { } prefab)
        {
            _cache.Invalidate();
            Select(prefab);
        }
    }

    /// <summary>
    /// Moves a file or folder into <paramref name="folder"/>, keeping what refers to it working: shader paths
    /// in the open scene and in .scene files, and the open scene's own file. Scripts are found by name, so
    /// they don't mind moving.
    /// </summary>
    public void Move(string relative, string folder)
    {
        if (Editor.Project.Root is not { } root) return;
        var source = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
        var name = Path.GetFileName(source);
        var destination = Path.Combine(folder, name);
        if (Path.GetDirectoryName(source) == folder.TrimEnd(Path.DirectorySeparatorChar) || source == folder) return;

        var isFolder = Directory.Exists(source);
        if (isFolder && IsUnder(folder, source))
        {
            Log.Warning($"Can't move {name} into itself.");
            return;
        }
        if (File.Exists(destination) || Directory.Exists(destination))
        {
            Log.Warning($"{Relative(root, folder)} already has something called {name}.");
            return;
        }
        try
        {
            if (isFolder) Directory.Move(source, destination);
            else
            {
                File.Move(source, destination);
                AssetDatabase.MoveSidecar(source, destination);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Error($"Couldn't move {relative}: {e.Message}");
            return;
        }

        var to = Relative(root, destination);
        ProjectMoves.UpdateReferences(Editor, root, relative, to);
        _cache.Invalidate();
        if (_selectedPath is { } selected && IsUnder(selected, source)) Select(destination + selected[source.Length..]);
        if (_folder is { } shown && IsUnder(shown, source)) _folder = destination + shown[source.Length..];
        Log.Info($"Moved {relative} to {to}.");
    }

    void DrawBreadcrumb(Gui gui, string root, string folder)
    {
        var steps = new List<(string Id, string Label)> { (root, Editor.Project.Name ?? Path.GetFileName(root)) };
        if (IsBuiltIn(folder))
        {
            steps.Add((BuiltIn, "Built in"));
            if (folder != BuiltIn) steps.Add((folder, folder[BuiltIn.Length..]));
        }
        else if (folder != root)
        {
            var path = root;
            foreach (var part in Path.GetRelativePath(root, folder).Split(Path.DirectorySeparatorChar))
            {
                path = Path.Combine(path, part);
                steps.Add((path, part));
            }
        }

        for (var i = 0; i < steps.Count; i++)
        {
            if (i > 0) { gui.SameLine(); gui.FieldLabel("›"); gui.SameLine(); }
            if (i == steps.Count - 1) gui.FieldLabel(steps[i].Label); // lined up with the buttons
            else
            {
                if (gui.Button($"{steps[i].Label}##crumb{i}")) Navigate(steps[i].Id);
                if (!IsBuiltIn(steps[i].Id)) AcceptMove(gui, steps[i].Id);
            }
        }
        gui.Separator();
    }

    void DrawBuiltInFolder(Gui gui, string folder)
    {
        if (folder == BuiltIn)
        {
            foreach (var sub in BuiltInFolders) FolderTile(gui, Editor.Project.Root!, sub, sub[BuiltIn.Length..]);
            return;
        }

        IEnumerable<BuiltInItem> items = folder switch
        {
            BuiltInComponents => EntityInspector.ComponentTypes.Select(t => new BuiltInItem(BuiltInKind.Component, t.Name)),
            BuiltInScripts => ScriptTypes.BuiltIn.Select(t => new BuiltInItem(BuiltInKind.Script, t.Name)),
            BuiltInPresets => ComponentPreset.BuiltIn.Select(p => new BuiltInItem(BuiltInKind.Preset, $"{p.Component}/{p.Name}")),
            BuiltInStyles => TerrainStyleFile.BuiltIn.Select(t => new BuiltInItem(BuiltInKind.TerrainStyle, t.Name)),
            _ => Shaders.BuiltIns.Select(s => new BuiltInItem(BuiltInKind.Shader, s.Name)),
        };
        if (_search.Trim() is { Length: > 0 } search) items = items.Where(i => i.Name.Contains(search, StringComparison.OrdinalIgnoreCase));
        foreach (var item in items)
        {
            NextTile(gui);
            gui.Tile($"{item.Name}##{item.Id}", Icons.For(item), _selectedPath == item.Id, TileSize);
            if (item.Description is { } description) gui.Tooltip(description);
            if (item.Kind is not (BuiltInKind.Preset or BuiltInKind.TerrainStyle)) gui.DragSource(item.Kind == BuiltInKind.Shader ? MeshRendererInspector.ShaderDragKind : EntityInspector.ComponentDragKind, item.Name, item.Name);
            if (gui.ItemClicked)
            {
                _selectedPath = item.Id;
                Editor.Selection.Select(item);
            }
        }
        gui.Space();
        gui.Paragraph(folder switch
        {
            BuiltInShaders => "Drag a shader onto a MeshRenderer's shader slot, or onto Add Layer.",
            BuiltInPresets => "Apply one from the right-click menu on a component's title. Copy it to Assets to change it: a preset in the project replaces the editor's of the same name.",
            BuiltInStyles => "Choose one in a Terrain's Simulate section. Copy it to Assets to change it: a style file in the project replaces the editor's of the same name.",
            _ => "Drag onto an object in the Hierarchy, or onto Add Component in the Inspector, to add it.",
        }, TextTone.Muted);
    }

    /// <summary>A .cs file under Assets/ outside any Editor folder (a project-relative path with /).</summary>
    public static bool IsGameScript(string relative)
    {
        if (!relative.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) return false;
        var parts = relative.Split('/');
        return parts[0] == "Assets" && !parts[..^1].Any(p => p.Equals("Editor", StringComparison.OrdinalIgnoreCase));
    }

    void Select(string id)
    {
        _selectedPath = id;
        if (!IsBuiltIn(id)) Editor.Selection.Select(new ProjectItem(id));
    }

    /// <summary>Shows a folder in the file view, opening the tree down to it.</summary>
    void Navigate(string id)
    {
        _folder = id;
        Select(id);
        if (IsBuiltIn(id)) { _revealInTree.Add(Editor.Project.Root!); _revealInTree.Add(BuiltIn); return; }
        for (var path = id; path is not null && IsUnder(path, Editor.Project.Root!); path = Path.GetDirectoryName(path))
            _revealInTree.Add(path);
    }

    void OpenFile(string root, string file)
    {
        var item = new ProjectItem(file);
        if (item.IsScene) Editor.Scenes.OpenWithProgress(Relative(root, file));
        else if (file.EndsWith(Prefabs.Extension, StringComparison.OrdinalIgnoreCase)) PrefabCommands.Open(Editor, Relative(root, file));
        else if (Models.IsModel(file)) PrefabCommands.PlaceModel(Editor, Relative(root, file));
        else if (file.EndsWith(UniverseFile.Extension, StringComparison.OrdinalIgnoreCase)) UniverseEditorPanel.OpenFile(Editor, Relative(root, file));
        else if (file.EndsWith(ShaderGraph.Extension, StringComparison.OrdinalIgnoreCase)) ShaderGraphPanel.OpenFile(Editor, Relative(root, file));
        else if (ClipFiles.IsClip(file)) AnimationPanel.OpenFile(Editor, Relative(root, file));
        else if (VisualGraphs.IsGraph(file)) VisualScriptPanel.OpenFile(Editor, Relative(root, file));
        else if (item.IsText) Editor.Project.OpenInCodeEditor(file);
        else Editor.Project.Reveal(file);
    }
}

public enum BuiltInKind { Component, Script, Shader, Preset, TerrainStyle }

/// <summary>A built-in component, script or shader, as selected in the Project panel's Built in folder.</summary>
public sealed record BuiltInItem(BuiltInKind Kind, string Name) : IInspectable
{
    public string Id => $"{ProjectPanel.BuiltIn}{Kind}/{Name}";

    static readonly Dictionary<string, string> ComponentDescriptions = new()
    {
        [nameof(MeshRenderer)] = "Draws a primitive shape with a shader, plus any shader layers on top.",
        [nameof(PaintedInstances)] = "Things painted onto the ground with the Scene view's nature painter: rocks, bushes, flowers from a palette, kept in a .scatter file and drawn in one call per brush, only what is in view.",
        [nameof(MeshInstances)] = "Draws the object's MeshRenderer many times in one draw call, only the copies in view: scatter rocks, trees and debris over an area (on a terrain if there is one), or add copies from a script.",
        [nameof(Camera)] = "What the Game view shows: the first active camera's view.",
        [nameof(NetworkManager)] = "Multiplayer settings for the scene: start as a host, a dedicated server or a client (or from a script), the address and port, and the prefab each player gets.",
        [nameof(NetworkObject)] = "Makes the object exist on every machine in a multiplayer game, so its scripts can use [Synced] fields and [ServerRpc] / [ClientRpc] methods.",
        [nameof(NetworkTransform)] = "Keeps the object's position and rotation the same on every machine, smoothly: sent by the server, or by its owner with client authority.",
        [nameof(Light)] = "A directional light, like the sun. The scene's first active light lights it.",
        [nameof(Rigidbody)] = "Moves the object with physics: gravity, collisions and forces.",
        [nameof(Ragdoll)] = "An active ragdoll: a physical body of capsules and joints follows the Animator's pose with muscles, so it can be shoved, stumble, fall, lie there and get back up. Needs an Animator on a humanoid model; works while the game plays.",
        [nameof(IKRig)] = "Procedural animation on top of the Animator: feet stand on stairs and slopes (the pelvis drops, legs bend, feet tip), the head turns to look at a target, and hands reach for objects. Needs an Animator on a rigged model with the usual humanoid bone names.",
        [nameof(FogVolume)] = "Fog in one place: a box or ball of mist, smoke or haze, lit by the sun, sky and nearby lamps like the scene's volumetric fog. Seen through post-processing.",
        [nameof(LightProbeGrid)] = "A grid of baked light: bake it and surfaces inside the box take their ambient light from the places near them (dimmer and greener under trees, open sky in a gap) instead of from the sky alone.",
        [nameof(ReflectionProbe)] = "Captures what's around it for shiny (PBR) surfaces inside its box to reflect: put one in each room or distinct area.",
        [nameof(Animator)] = "Plays a rigged model's animations: one clip on a loop, or a state machine (a .animator file) that blends clips as scripts set parameters. Bones move on the CPU, so shadows and clicking follow.",
        [nameof(NavMeshSurface)] = "Says the scene has ground to find paths over, and for what size of agent: the static colliders and terrain are baked into a navigation mesh when the game starts.",
        [nameof(NavAgent)] = "Walks the object to a destination over the navigation mesh, round walls and obstacles. Scripts call SetDestination(point); a Planner's action calls MoveTo(point).",
        [nameof(NavLink)] = "Joins two places agents can't walk between: a gap to jump, a wall to climb, a portal. Doors and ladders need none.",
        [nameof(Planner)] = "Plans what the object does with a hierarchical task network: it reads a domain file, makes a plan from its facts, carries it out one action at a time (each a method on its scripts) and plans again when something more important comes up.",
        [nameof(CharacterController)] = "Walks a character: slides along walls, climbs stairs and slopes, falls and jumps. Scripts call SimpleMove(velocity) each frame.",
        [nameof(Terrain)] = "Hills and valleys: sculpt and paint ground with brushes. Solid to physics, with its height and slope available to scripts.",
        [nameof(ParticleSystem)] = "Emits many small pictures that move, change and fade: fire, smoke, sparks, rain, magic. Start from a preset.",
        [nameof(LevelBlock)] = "A piece of a level you build in the Scene view: pull faces, cut doors and windows, paint each side.",
        [nameof(Breakable)] = "Breaks into real pieces when it is hit, shot or blown up: walls that keep standing round the hole, windows, crates, pots. Start from a material.",
        [nameof(Explosive)] = "Blows up: when it is broken, touched, or its fuse runs out. Breaks what is round it, throws bodies about and sets off others.",
        [nameof(SaveThis)] = "Ticks for what a saved game keeps of this object: its place, whether it is on or destroyed, and any field.",
        [nameof(SaveAction)] = "Saves, loads or starts a new game: a save point to walk into, a Continue button, an autosave.",
        [nameof(Feedback)] = "Game feel: a list of effects (shake, squash, flash, freeze, sound, sparks, floating numbers) that go off together with one Play().",
        [nameof(OnRope)] = "Sits at a place along a Rope and moves with it: a lamp on a string of lights.",
        [nameof(Rope)] = "A rope, cable or hose from this object to another: it hangs, swings, lies on things, holds what is tied to it and can be cut. Drawn by a Mesh Renderer beside it.",
        [nameof(Cloth)] = "Cloth that hangs, folds, blows in the wind and rests on things: flags, capes, curtains, skirts, tablecloths. Makes its own sheet or uses a model. Drawn by a Mesh Renderer on the same object.",
        [nameof(SpringBones)] = "Makes chosen bones swing by themselves as a character moves: hair, tails, ears, straps. Needs an Animator on the same object.",
        [nameof(Decal)] = "Projects a picture onto whatever is in its box: bullet holes, blood, posters, puddles, road markings. Part of the surface, so it is lit and shadowed like it.",
        [nameof(LineRenderer)] = "Draws a line through points, along a Spline, or from this object to another: ropes, beams, paths. A flat ribbon that faces the camera or lies on the ground.",
        [nameof(TrailRenderer)] = "Leaves a fading ribbon behind the object as it moves: sword swings, tracers, skid marks.",
        [nameof(AudioSource)] = "Plays a sound (WAV, OGG or MP3) from the object: positional, fading with distance, on a mixer bus. Scripts call Play(), Stop() and Pause().",
        [nameof(AudioListener)] = "Where sounds are heard from: put it on the camera or the player. With none, the first active camera is used.",
        [nameof(CameraRig)] = "Makes the camera follow something: third person, orbit, first person, vehicle chase, on a rail, or fixed and watching. It moves on springs, leads where the target is going and keeps out of walls.",
        [nameof(EnvironmentDirector)] = "Sets the whole look of the scene from one preset (time of day, clouds, rain and wind, haze and mist) and blends from one to the next: Clear Summer Afternoon, Golden Hour, Coastal Mist, Heavy Rainfall...",
        [nameof(FlowingWater)] = "A terrain's rivers and lakes, formed by rain running over the ground instead of drawn: as wide as their water, joining, filling hollows and running out to sea.",
        [nameof(FellableTrees)] = "Trees that can be cut down and knocked over: every tree on this object and under it. Bullets and scripts wear them down, a heavy body breaks them, and they topple away from the blow and leave a stump.",
        [nameof(Zone)] = "A space that knows what is in it: which players are in the room, whether the ball is over the line. Scripts ask it for what is inside by tag, and hear when things come and go.",
        [nameof(ReverbZone)] = "Makes sounds echo like the space they're in while the listener is inside its box: a room, a hall, a cave, a forest. Under water, sound is muffled without one.",
        [nameof(Volume)] = "Post-processing for the camera: exposure, tonemapping, bloom, colour grading, vignette, grain and ambient occlusion. Global, or a box the camera walks into.",
        [nameof(PhotoMode)] = "Lets players hold the game still and take pictures of it, with a free camera, focus, light and colour.",
        [nameof(StreamedWorld)] = "An open world: what is under it is cut into cells, and only those near the player are in the game. The rest is seen from afar as simplified stand-ins.",
        [nameof(ScenePart)] = "Puts another scene's objects here while the game plays: at the start, when the camera comes near, or from a script. Read in the background.",
        [nameof(SceneLink)] = "Goes to another scene (through a loading screen if you like): on start, on a button click, on a trigger, or from a script.",
        [nameof(Outline)] = "Comic-book ink lines around the object and its children: silhouettes, creases and overlapping parts.",
        [nameof(Joint)] = "Joins this object to another (or to the world): fixed, hinge, ball, slider, spring or rope.",
        [nameof(Collider)] = "A physical shape: a box, sphere, capsule or cylinder. Without a Rigidbody, it's static scenery. An object can have several.",
        [nameof(Canvas)] = "The root of a game UI, drawn over the game. Put UI elements on its children.",
        [nameof(UILayoutGroup)] = "Arranges children in a row, column or grid.",
        [nameof(UIPanel)] = "A coloured, rounded rectangle: backgrounds, frames and bars.",
        [nameof(UIText)] = "Text on screen: scores, labels, messages. Scripts set its Text.",
        [nameof(UIButton)] = "A clickable button: scripts check Clicked, or it calls a method you choose.",
        [nameof(UISlider)] = "A draggable value, or (not interactable) a progress or health bar.",
        [nameof(UIToggle)] = "An on/off checkbox with a label.",
        [nameof(UITextBox)] = "A box the player types in: a name, a chat message, a password. With a gamepad, a keyboard opens on the screen.",
        [nameof(UIImage)] = "A picture: an icon, a portrait, a frame, a bar that fills, or live what a camera sees.",
        [nameof(UIMap)] = "A map of what is around the player, seen from above, with every Marker on it.",
        [nameof(UICompass)] = "A strip that shows which way the player looks, with every Marker on it.",
        [nameof(UIMarkers)] = "Shows Markers over the picture with their names and distances, and points to those out of sight.",
        [nameof(UIQuests)] = "The player's quests with their steps: a small list at the side, or a journal in a menu.",
        [nameof(Health)] = "How much it can take. Bullets, blasts, falls and Hurts zones take from it.",
        [nameof(WeakSpot)] = "A part of a body where a blow counts for more, or less.",
        [nameof(Distortion)] = "Bends what is seen through it: hot air over a fire, a shockwave, a ball of glass.",
        [nameof(DayAndNight)] = "Runs the clock while the game plays: the sun rises and sets, and scripts are told.",
        [nameof(NightLights)] = "Turns the lights on it and under it on when it gets dark, and off in the morning.",
        [nameof(GridVeil)] = "Hides a Grid's tiles until the player's pieces have seen them, and what goes on where they aren't looking.",
        [nameof(CharacterMovement)] = "Walks, runs, jumps, crouches, slides, vaults, climbs ledges and ladders, swims and dives, by the player's actions or a script. Needs a Character Controller.",
        [nameof(Ladder)] = "A ladder for characters with Character Movement. A Mesh Renderer beside it draws it.",
        [nameof(Sprite)] = "A flat picture, or a sprite sheet's animation. A Mesh Renderer beside it with the Sprite shader draws it.",
        [nameof(Tilemap)] = "A flat level painted with the tiles of a sprite sheet, solid if you like. A Mesh Renderer beside it with the Sprite shader draws it.",
        [nameof(OneWayPlatform)] = "Lets characters with Platformer Movement jump up through its collider and land on top.",
        [nameof(PlatformerMovement)] = "Runs, jumps, slides down walls and dashes through a level seen from the side. Needs a Character Controller.",
        [nameof(TopDownMovement)] = "Walks up, down, left and right over a level seen from above.",
        [nameof(CameraFollow2D)] = "Keeps the camera on something in a flat level, looks ahead of it, and stops at the level's edges.",
        [nameof(Parallax)] = "Moves a background with the camera so that it seems far away.",
        [nameof(PlayingCard)] = "A card with a front and a back that turns over. A Mesh Renderer beside it with the Card shader draws it.",
        [nameof(CardFlip)] = "Turns a card over, or all the cards under it one after another: when clicked, pointed at, on a key, at the start, or every so often.",
        [nameof(CardPile)] = "A draw or discard pile: it holds a deck, shuffles it, deals from it, and is as thick as it is full.",
        [nameof(CardHand)] = "Cards held in a fan, or lying in a row. The one pointed at rises, and it can be moved along or dragged out to play it.",
        [nameof(CardTarget)] = "Something cards can be played on: an enemy, a slot, the table.",
        [nameof(CardPlayer)] = "Ties a draw pile, a hand and a discard pile together with turns and energy.",
        [nameof(Fighter)] = "Someone in a card battle: guard, statuses and, for a foe, the moves it chooses from. Health beside it is what it can lose.",
        [nameof(CardBattle)] = "Runs a card battle: the player's turn, then each foe does what it showed it would, until one side is gone.",
        [nameof(UIFighters)] = "Every fighter's health, guard and statuses, and what each foe is about to do.",
        [nameof(UIDeckBuilder)] = "A screen to put a deck together on, from the cards the player has.",
        [nameof(UICardChoice)] = "A screen to choose a card on: a reward, one to upgrade, one to be rid of.",
        [nameof(UIRunMap)] = "The branching map of a run, to choose the next stop on.",
        [nameof(GridMover)] = "Walks over a Grid from cell to cell, finds its way round walls and others, and can have so many moves a turn.",
        [nameof(DailyRoutine)] = "Where a character is at each hour of the day. It walks there with its Nav Agent.",
        [nameof(Spawner)] = "Makes copies of prefabs while the game runs: a trickle, a set number, or waves.",
        [nameof(Footsteps)] = "Steps heard as a character walks, runs and lands, by what is underfoot. Has sounds of its own.",
        [nameof(GroundIs)] = "Says what an object is made of, for footsteps: wood, metal, gravel.",
        [nameof(Hurts)] = "Hurts what touches it, or heals it with an amount below 0.",
        [nameof(Checkpoint)] = "Whoever walks in comes back here when their health is gone.",
        [nameof(UIHealth)] = "A bar of somebody's health, or one over every head.",
        [nameof(Usable)] = "The player can use it with a key: a door, a lever, a person to talk to.",
        [nameof(Door)] = "Swings, slides or lifts its object open and shut.",
        [nameof(UIPrompt)] = "Tells the player what they can use and with which key.",
        [nameof(UISubtitles)] = "What is said and heard, in writing.",
        [nameof(UITrade)] = "A list of what a shop sells or buys, or a workbench makes.",
        [nameof(Shop)] = "Sells items to the player, and buys them.",
        [nameof(CraftStation)] = "Makes things out of what the player has, by recipes: a forge, a stove, a workbench.",
        [nameof(UIInventory)] = "An inventory as a grid of slots, to drag things between.",
        [nameof(Inventory)] = "Slots that hold items: a bag, a chest, a belt.",
        [nameof(ItemPickup)] = "An item lying in the world, picked up by walking into it.",
        [nameof(AchievementAction)] = "Unlocks an achievement, or counts towards one, without a script: a place reached, an enemy beaten, a shell picked up.",
        [nameof(UIAchievements)] = "The game's achievements for the player, with how far along each is.",
        [nameof(QuestAction)] = "Moves quests on without a script: herbs to pick up, a place to reach, an enemy to beat.",
        [nameof(Marker)] = "Makes an object show on maps, compasses and over the picture: a goal, a shop, an enemy.",
        [nameof(UIDropdown)] = "One choice of several, from a list that opens over everything.",
        [nameof(UIKeyBinding)] = "The key or button an action is on: click it to pick another, or use it as a prompt that is always right.",
        [nameof(ControlsMenu)] = "Makes a menu a controls menu: a line for every action, with boxes to change its keys.",
        [nameof(ResetControls)] = "On a button: puts the player's keys back as the project has them.",
    };

    public string? Description => Kind switch
    {
        BuiltInKind.Component => ComponentDescriptions.GetValueOrDefault(Name),
        BuiltInKind.Script => ScriptTypes.BuiltIn.FirstOrDefault(t => t.Name == Name) is { } type ? ScriptTypes.Description(type) : null,
        BuiltInKind.Preset => $"Ready-made values for a {Name.Split('/')[0]}.",
        BuiltInKind.TerrainStyle => "How a Terrain's simulated land is shaped, worn and painted: the starting shape, the erosion settings and the paint rules.",
        _ => Shaders.Find(Name)?.Description,
    };

    public void OnInspectorGui(Gui gui, IEditorContext editor)
    {
        gui.Heading(Name);
        gui.Text($"Built-in {(Kind == BuiltInKind.TerrainStyle ? "terrain style" : Kind.ToString().ToLowerInvariant())}", TextTone.Muted);
        if (Description is { } description) gui.Paragraph(description);
        gui.Space();

        switch (Kind)
        {
            case BuiltInKind.Shader when Shaders.Find(Name) is { } shader:
                if (shader.Blend != ShaderBlend.Opaque) gui.LabeledValue("Blend", shader.Blend.ToString());
                foreach (var property in shader.Properties)
                    gui.LabeledValue(ReflectionInspector.Pretty(property.Name), property.Kind.ToString().ToLowerInvariant() + (property.Tooltip is { } t ? $": {t}" : ""));
                gui.Space();
                if (editor.Project.Root is not null && gui.Button("Copy to Assets to Edit")) MeshRendererInspector.CopyShaderToAssets(editor, shader);
                break;
            case BuiltInKind.Script when ScriptTypes.BuiltIn.FirstOrDefault(t => t.Name == Name) is { } type:
                foreach (var member in ReflectionInspector.Members(type))
                    gui.LabeledValue(member.Label, member.Type.Name);
                gui.Space();
                gui.Paragraph("Add it from Add Component, or drag it onto an object.", TextTone.Muted);
                break;
            case BuiltInKind.Component:
                gui.Paragraph("Add it from Add Component, or drag it onto an object.", TextTone.Muted);
                if (EntityInspector.ComponentTypes.FirstOrDefault(t => t.Name == Name) is { } component && editor.Project.Root is not null)
                {
                    gui.Space();
                    var changed = editor.Inspectors.FindOverride(component) is not null;
                    if (gui.Button(changed ? "Open the Project's Inspector" : "Copy Inspector to Assets to Edit##copyInspector")) ComponentMenu.EditInspector(editor, component);
                    gui.Tooltip("Its Inspector is a file: the editor's own is copied into Assets/Editor/Inspectors/, and the copy takes its place. Delete the file to go back.");
                }
                break;
            case BuiltInKind.TerrainStyle when TerrainStyleFile.BuiltIn.FirstOrDefault(t => t.Name == Name) is { } style:
                gui.LabeledValue("Starting shape", style.Settings.Style.ToString());
                gui.LabeledValue("Size", $"{style.Settings.Size.X:0} × {style.Settings.Size.Z:0} m, up to {style.Settings.Size.Y:0} m high");
                gui.LabeledValue("Layers", string.Join(", ", style.Materials.Layers.Select(l => l.Name)));
                gui.LabeledValue("Rules", style.Materials.Rules.Count.ToString());
                gui.Space();
                if (editor.Project.Root is not null && gui.Button("Copy to Assets to Edit##copyStyle") && TerrainStyleLibrary.CopyToAssets(editor, style) is { } stylePath)
                    editor.Selection.Select(new ProjectItem(stylePath));
                break;
            case BuiltInKind.Preset when Name.Split('/') is [var componentName, var presetName] && ComponentPreset.BuiltIn.FirstOrDefault(p => p.Component == componentName && p.Name == presetName) is { } preset:
                foreach (var (key, value) in preset.Values.Take(12)) gui.LabeledValue(ReflectionInspector.Pretty(key), value?.ToJsonString() ?? "null");
                if (preset.Values.Count > 12) gui.Text($"... and {preset.Values.Count - 12} more", TextTone.Muted);
                gui.Space();
                if (editor.Project.Root is not null && gui.Button("Copy to Assets to Edit##copyPreset") && PresetLibrary.CopyToAssets(editor, preset) is { } path)
                    editor.Selection.Select(new ProjectItem(path));
                break;
        }
    }
}
