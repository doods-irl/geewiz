using System.Numerics;
using Geewiz.Core;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// The changes the flow view makes to the project: joining and unjoining, adding scenes, menus and buttons. Each one edits the scene
/// files (or the open scene, in memory, so nothing the user hasn't saved is lost) and says what is wrong when it can't.
/// </summary>
public static class SceneFlowEditor
{
    // ---------------------------------------------------------------- rules

    /// <summary>Why a link from an output to an input can't be made (null: it can).</summary>
    public static string? Validate(SceneFlowModel model, GraphPortRef from, GraphPortRef to)
    {
        if (model.Node(from.NodeId) is not { } source || model.Node(to.NodeId) is not { } target) return "That isn't there any more";
        if (target.Kind == FlowNodeKind.Missing) return "There's no such scene";

        var rule = source.Kind switch
        {
            FlowNodeKind.Entry => target.Kind == FlowNodeKind.Scene ? null : "The game starts in a scene",
            FlowNodeKind.Scene when from.PortId == "menu" => "A scene shows its start menu by itself: tick Shown at start on the menu",
            FlowNodeKind.Scene => target.Kind == FlowNodeKind.Scene ? null : from.PortId == "next" ? "A scene can go to another scene" : "A loading screen loads a scene",
            FlowNodeKind.Menu when from.PortId == "back" =>
                target.Kind == FlowNodeKind.Menu && source.ScenePath == target.ScenePath && source.Id != target.Id
                    ? null : "Back must lead to another menu in this scene",
            FlowNodeKind.Menu when target.Kind == FlowNodeKind.Menu => target.ScenePath == source.ScenePath ? null : "A button can only show a menu of its own scene",
            FlowNodeKind.Menu => target.Kind == FlowNodeKind.Scene ? null : "A button shows a menu or goes to a scene",
            _ => "These can't be joined",
        };
        if (rule is not null) return rule;
        return model.Links.Any(l => l.FromNode == from.NodeId && l.FromPort == from.PortId && l.ToNode == to.NodeId && l.ToPort == to.PortId) ? "Already linked" : null;
    }

    // ---------------------------------------------------------------- joining and unjoining

    /// <summary>Makes a link. Returns what went wrong, or null.</summary>
    public static string? Connect(IEditorContext editor, SceneFlowModel model, GraphConnect link)
    {
        if (editor.Project.Root is not { } root) return "No project is open.";
        if (Validate(model, new GraphPortRef(link.FromNode, link.FromPort, PortSide.Output), new GraphPortRef(link.ToNode, link.ToPort, PortSide.Input)) is { } why) return why;
        var from = model.Node(link.FromNode)!;
        var to = model.Node(link.ToNode)!;

        switch (from.Kind)
        {
            case FlowNodeKind.Entry:
                FlowFiles.SaveStart(root, to.ScenePath);
                return null;

            case FlowNodeKind.Scene when link.FromPort == "next":
            {
                var name = NameFor(model, to.ScenePath!);
                Edit(editor, from.ScenePath!, scene => scene.Create($"Go to {to.Title}").Add(new SceneLink { Target = name, When = SceneLinkTrigger.OnStart }));
                return null;
            }

            case FlowNodeKind.Scene when link.FromPort == "default":
                Edit(editor, from.ScenePath!, scene => scene.Loading.Target = NameFor(model, to.ScenePath!));
                return null;

            case FlowNodeKind.Scene when link.FromPort.StartsWith("route:", StringComparison.Ordinal):
            {
                var id = link.FromPort["route:".Length..];
                Edit(editor, from.ScenePath!, scene => scene.Loading.Routes[id] = NameFor(model, to.ScenePath!));
                return null;
            }

            case FlowNodeKind.Menu when link.FromPort == "back" && from.MenuEntity is { } menu:
                var destination = model.Scene(to.ScenePath!)?.Menus.FirstOrDefault(m => m.EntityId == to.MenuEntity);
                if (destination == null) return "Menu no longer available";
                SetBack(editor, from.ScenePath!, menu, destination.Id);
                return null;
            case FlowNodeKind.Menu when link.FromPort.StartsWith("button:", StringComparison.Ordinal):
            {
                if (!Guid.TryParse(link.FromPort["button:".Length..], out var buttonId)) return "That button isn't there any more.";
                if (to.Kind == FlowNodeKind.Menu)
                {
                    var menuId = model.Scene(to.ScenePath!)?.Menus.FirstOrDefault(m => m.EntityId == to.MenuEntity)?.Id ?? to.Title;
                    EditButton(editor, from.ScenePath!, buttonId, b => { b.MenuTarget = menuId; b.SceneTarget = ""; b.TransitionId = ""; b.LoadingScene = ""; });
                }
                else if (to.SceneKind == SceneKind.Loading)
                {
                    // Through a loading screen's named route: a fresh route, to be pointed at a scene next.
                    var route = FreeRoute(model.Scene(to.ScenePath!));
                    Edit(editor, to.ScenePath!, scene => scene.Loading.Routes[route] = "");
                    EditButton(editor, from.ScenePath!, buttonId, b => { b.MenuTarget = ""; b.SceneTarget = ""; b.TransitionId = route; b.LoadingScene = NameFor(model, to.ScenePath!); });
                }
                else
                {
                    var name = NameFor(model, to.ScenePath!);
                    EditButton(editor, from.ScenePath!, buttonId, b => { b.MenuTarget = ""; b.TransitionId = ""; b.SceneTarget = name; });
                }
                return null;
            }
        }
        return "These can't be joined.";
    }

    /// <summary>Removes a link (what it came from in the scene files: a component, a button's target, a route).</summary>
    public static void Disconnect(IEditorContext editor, SceneFlowModel model, string linkId)
    {
        if (editor.Project.Root is not { } root || model.Link(linkId) is not { } link) return;
        var source = link.Source;
        switch (link.Kind)
        {
            case FlowLinkKind.Start:
                FlowFiles.SaveStart(root, null);
                break;
            case FlowLinkKind.SceneLink when source is { ScenePath: { } path, Entity: { } entityId }:
                Edit(editor, path, scene =>
                {
                    if (scene.Find(entityId) is not { } entity) return;
                    var found = entity.Components.OfType<SceneLink>().Skip(source.Index).FirstOrDefault();
                    if (found is not null) entity.Remove(found);
                    // The object made only to carry the link goes with it.
                    if (entity.Components.Count == 0 && entity.Children.Count == 0 && entity.Name.StartsWith("Go to ", StringComparison.Ordinal)) scene.Detach(entity);
                });
                break;
            case FlowLinkKind.MenuBack when source is { ScenePath: { } path, Entity: { } menu }:
                SetBack(editor, path, menu, "");
                break;
            case FlowLinkKind.ButtonMenu or FlowLinkKind.ButtonScene or FlowLinkKind.ButtonRoute when source is { ScenePath: { } path, Entity: { } buttonId }:
                EditButton(editor, path, buttonId, b => { b.MenuTarget = ""; b.SceneTarget = ""; b.TransitionId = ""; b.LoadingScene = ""; });
                break;
            case FlowLinkKind.LoadingTarget when source.ScenePath is { } path:
                Edit(editor, path, scene => scene.Loading.Target = null);
                break;
            case FlowLinkKind.LoadingRoute when source is { ScenePath: { } path, Route: { } route }:
                Edit(editor, path, scene => scene.Loading.Routes[route] = ""); // the route stays, open, for a button to still use
                break;
        }
    }

    /// <summary>Whether a link can be removed here (links the view works out itself can't).</summary>
    static void SetBack(IEditorContext editor, string path, Guid id, string value)
    {
        if (editor.Scenes.Path == path && editor.Scenes.Active.Find(id)?.Get<UIMenu>() is { } menu)
        {
            var old = menu.BackMenu;
            void Set(string target) { menu.BackMenu = target; SceneFlowCache.Invalidate(); }
            editor.Undo.Execute("Change Back destination", () => Set(value), () => Set(old));
        }
        else Edit(editor, path, scene => { if (scene.Find(id)?.Get<UIMenu>() is { } item) item.BackMenu = value; });
    }

    public static bool CanDisconnect(FlowLink link) => link.Kind is not (FlowLinkKind.MenuAtStart or FlowLinkKind.LoadingPassThrough);

    // ---------------------------------------------------------------- making things

    /// <summary>A new scene file in Assets/Scenes, of a kind. Returns its project-relative path.</summary>
    public static string CreateScene(IEditorContext editor, SceneKind kind, string? name = null)
    {
        var root = editor.Project.Root ?? throw new InvalidOperationException("No project is open.");
        var folder = Path.Combine(root, "Assets", "Scenes");
        Directory.CreateDirectory(folder);
        name ??= kind switch { SceneKind.Menu => "New Menu", SceneKind.Loading => "New Loading Screen", _ => "New Scene" };
        var unique = name;
        for (var n = 2; File.Exists(Path.Combine(folder, unique + SceneFile.Extension)); n++) unique = $"{name} {n}";

        var scene = kind == SceneKind.World ? Scene.CreateDefault(unique) : new Scene { Name = unique };
        scene.Name = unique;
        scene.Kind = kind;
        if (kind == SceneKind.Menu) AddMenuTo(scene, "Main");
        SceneFile.Save(scene, Path.Combine(folder, unique + SceneFile.Extension));
        AssetUsage.Refresh();
        return $"Assets/Scenes/{unique}{SceneFile.Extension}";
    }

    /// <summary>Adds a menu (a panel under a canvas) to a scene; the first one in a scene starts visible.</summary>
    public static Guid AddMenu(IEditorContext editor, string scenePath, string id)
    {
        var created = Guid.Empty;
        Edit(editor, scenePath, scene => created = AddMenuTo(scene, id).Id);
        return created;
    }

    static Entity AddMenuTo(Scene scene, string id)
    {
        var canvas = scene.All().FirstOrDefault(e => e.Get<Canvas>() is not null) ?? scene.Create("Canvas");
        if (canvas.Get<Canvas>() is null) canvas.Add(new Canvas());
        var unique = id;
        var existing = scene.All().Select(e => e.Get<UIMenu>()?.Id).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (var n = 2; existing.Contains(unique); n++) unique = $"{id} {n}";
        var menu = scene.Create(unique, canvas);
        menu.Add(new UIMenu { Id = unique, StartVisible = existing.Count == 0 });
        menu.Add(new UIPanel { Size = new Vector2(720, 620) });
        return menu;
    }

    /// <summary>Adds a button to a menu, below the ones it has. Returns the button's object.</summary>
    public static Guid AddButton(IEditorContext editor, string scenePath, Guid menuEntity, string text = "Button")
    {
        var created = Guid.Empty;
        Edit(editor, scenePath, scene =>
        {
            if (scene.Find(menuEntity) is not { } menu) return;
            var count = menu.Children.Count(c => c.Get<UIButton>() is not null);
            var button = scene.Create(text, menu);
            button.Add(new UIButton { Text = text, Offset = new Vector2(0, -150 + count * 88), Size = new Vector2(360, 68) });
            created = button.Id;
        });
        return created;
    }

    /// <summary>The first route name ("1", "2"...) a loading screen doesn't use.</summary>
    public static string FreeRoute(FlowScene? screen)
    {
        var used = screen?.Routes.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];
        for (var n = 1; ; n++) if (!used.Contains(n.ToString())) return n.ToString();
    }

    // ---------------------------------------------------------------- editing scene files

    /// <summary>Changes a scene: the open one in memory (marked unsaved), any other in its file.</summary>
    public static void Edit(IEditorContext editor, string scenePath, Action<Scene> change)
    {
        if (editor.Scenes.Path == scenePath)
        {
            change(editor.Scenes.Active);
            editor.Scenes.MarkDirty();
            return;
        }
        if (editor.Project.Root is not { } root) return;
        var full = Path.Combine(root, scenePath);
        try
        {
            var scene = SceneFile.Load(full);
            change(scene);
            SceneFile.Save(scene, full);
            AssetUsage.Refresh();
        }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException or InvalidDataException)
        {
            Log.Error($"Couldn't change {scenePath}: {e.Message}");
        }
    }

    public static void EditButton(IEditorContext editor, string scenePath, Guid buttonEntity, Action<UIButton> change) =>
        Edit(editor, scenePath, scene =>
        {
            if (scene.Find(buttonEntity)?.Get<UIButton>() is { } button) change(button);
        });

    public static void EditSceneLink(IEditorContext editor, string scenePath, Guid entity, int index, Action<SceneLink> change) =>
        Edit(editor, scenePath, scene =>
        {
            if (scene.Find(entity)?.Components.OfType<SceneLink>().Skip(index).FirstOrDefault() is { } link) change(link);
        });

    /// <summary>Gives a menu a new name, and the buttons of its scene that show it follow.</summary>
    public static void RenameMenu(IEditorContext editor, string scenePath, Guid menuEntity, string newId)
    {
        newId = newId.Trim();
        if (newId.Length == 0) return;
        Edit(editor, scenePath, scene =>
        {
            if (scene.Find(menuEntity) is not { } entity || entity.Get<UIMenu>() is not { } menu) return;
            var old = menu.Id;
            if (scene.All().Any(e => e.Get<UIMenu>() is { } other && other != menu && string.Equals(other.Id, newId, StringComparison.OrdinalIgnoreCase)))
            {
                Log.Warning($"A menu named {newId} already exists.");
                return;
            }
            foreach (var item in scene.All().Select(e => e.Get<UIMenu>()).OfType<UIMenu>())
                if (!string.IsNullOrWhiteSpace(old) && string.Equals(item.BackMenu, old, StringComparison.OrdinalIgnoreCase)) item.BackMenu = newId;
            foreach (var button in scene.All().Select(e => e.Get<UIButton>()).OfType<UIButton>().Where(b => !string.IsNullOrWhiteSpace(old) && string.Equals(b.MenuTarget, old, StringComparison.OrdinalIgnoreCase)))
                button.MenuTarget = newId;
            menu.Id = newId;
            entity.Name = newId;
        });
    }

    /// <summary>Makes a menu the one shown when its scene starts (the others in its canvas are not).</summary>
    public static void ShowMenuAtStart(IEditorContext editor, string scenePath, Guid menuEntity) =>
        Edit(editor, scenePath, scene =>
        {
            foreach (var entity in scene.All())
                if (entity.Get<UIMenu>() is { } menu) menu.StartVisible = entity.Id == menuEntity;
        });

    public static void DeleteButton(IEditorContext editor, string scenePath, Guid buttonEntity) =>
        Edit(editor, scenePath, scene =>
        {
            if (scene.Find(buttonEntity) is { } entity) scene.Detach(entity);
        });

    public static void SetKind(IEditorContext editor, string scenePath, SceneKind kind) => Edit(editor, scenePath, scene => scene.Kind = kind);

    /// <summary>What to call a scene when something points at it: its name, unless another scene has the same one (then its path).</summary>
    public static string NameFor(SceneFlowModel model, string scenePath)
    {
        var scene = model.Scene(scenePath);
        if (scene is null) return scenePath;
        return model.Scenes.Count(s => string.Equals(s.Name, scene.Name, StringComparison.OrdinalIgnoreCase)) > 1 ? scenePath : scene.Name;
    }
}
