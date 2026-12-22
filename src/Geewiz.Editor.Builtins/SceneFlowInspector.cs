using Geewiz.Core;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// What is selected in the scene flow, shown in the Inspector: a scene, a menu, a link, or (with nothing chosen) the project's flow.
/// It holds ids only and reads the flow afresh each frame, so it always shows what the files say.
/// </summary>
public sealed record FlowItem(string? NodeId, string? LinkId) : IInspectable
{
    static readonly string[] KindNames = ["Game (gameplay)", "Menu", "Loading screen"];
    static readonly string[] WhenNames = ["On start", "On click", "On trigger", "From script"];

    // Text being typed, until the box is let go (so a rename doesn't rewrite files on every key).
    static readonly Dictionary<string, string> Typing = [];

    public void OnInspectorGui(Gui gui, IEditorContext editor)
    {
        var model = SceneFlowCache.Get(editor);
        if (LinkId is not null)
        {
            if (model.Link(LinkId) is { } link) DrawLink(gui, editor, model, link);
            else gui.Text("That link is gone.", TextTone.Muted);
        }
        else if (NodeId is not null)
        {
            if (model.Node(NodeId) is { } node) DrawNode(gui, editor, model, node);
            else gui.Text("That isn't in the flow any more.", TextTone.Muted);
        }
        else DrawOverview(gui, editor, model);
    }

    // ---------------------------------------------------------------- the whole flow

    static void DrawOverview(Gui gui, IEditorContext editor, SceneFlowModel model)
    {
        gui.Heading("Scene & Menu Flow");
        string? start = model.StartScene is { } path ? model.Scene(path)?.Name : null;
        using (gui.LabelsOnLeft(.3f))
        {
            if (ProjectScenes.Picker(gui, editor, "First scene", ref start, "Choose the scene the game starts in") && editor.Project.Root is { } root)
            {
                FlowFiles.SaveStart(root, start is null ? null : model.Resolve(start));
                SceneFlowCache.Invalidate();
            }
        }
        gui.LabeledValue("Scenes", model.Scenes.Count.ToString());
        gui.LabeledValue("Menus", model.Scenes.Sum(s => s.Menus.Count).ToString());

        gui.Space();
        if (model.Issues.Count == 0) gui.Text("Nothing is wrong with the flow.", TextTone.Success);
        else
        {
            gui.Heading("Problems");
            foreach (var issue in model.Issues) gui.Paragraph(issue.Message, TextTone.Warning);
        }
        gui.Space();
        gui.Paragraph("Drag from a dot on the right of a node to the dot on the left of another to join them. Drop on empty space to make a new scene. " +
            "Select a link and press Delete to remove it. Right-click for more. Middle or right drag pans, the wheel zooms.", TextTone.Muted);
    }

    // ---------------------------------------------------------------- nodes

    void DrawNode(Gui gui, IEditorContext editor, SceneFlowModel model, FlowNode node)
    {
        switch (node.Kind)
        {
            case FlowNodeKind.Entry: DrawOverview(gui, editor, model); break;
            case FlowNodeKind.Scene: DrawScene(gui, editor, model, node); break;
            case FlowNodeKind.Menu: DrawMenu(gui, editor, model, node); break;
            case FlowNodeKind.Missing: DrawMissing(gui, editor, node); break;
        }
    }

    static void DrawScene(Gui gui, IEditorContext editor, SceneFlowModel model, FlowNode node)
    {
        var path = node.ScenePath!;
        var scene = model.Scene(path);
        gui.Heading(node.Title);
        gui.LabeledValue("File", path);

        var kind = (int)node.SceneKind;
        using (gui.LabelsOnLeft(.3f))
            if (gui.Dropdown("Kind", ref kind, KindNames)) { SceneFlowEditor.SetKind(editor, path, (SceneKind)kind); SceneFlowCache.Invalidate(); }

        if (gui.Button("Open Scene")) editor.Scenes.OpenWithProgress(path);
        gui.SameLine();
        using (gui.Disabled(model.StartScene == path))
            if (gui.Button("Set as Game Start") && editor.Project.Root is { } root) { FlowFiles.SaveStart(root, path); SceneFlowCache.Invalidate(); }
        gui.SameLine();
        if (gui.Button("Show in Project")) AssetSlots.Reveal(editor, path);

        gui.Space();
        var from = model.Links.Where(l => l.ToNode == path && l.Kind != FlowLinkKind.MenuAtStart).ToList();
        gui.Heading("Reached from");
        if (from.Count == 0) gui.Text(model.StartScene == path ? "The start of the game." : "Nothing yet.", TextTone.Muted);
        foreach (var link in from) gui.Bullet(Describe(model, link));

        gui.Space();
        gui.Heading("Goes to");
        var to = model.Links.Where(l => l.FromNode == path && l.Kind != FlowLinkKind.MenuAtStart).ToList();
        if (to.Count == 0) gui.Text("Nowhere. Drag from its right edge to a scene.", TextTone.Muted);
        foreach (var link in to) gui.Bullet(Describe(model, link));

        if (scene is { Kind: SceneKind.Loading }) DrawRoutes(gui, editor, model, scene);

        if (scene is { Kind: not SceneKind.Loading })
        {
            gui.Space();
            gui.Heading("Menus");
            foreach (var menu in scene.Menus)
                if (gui.Button($"{menu.Id}  ({menu.Buttons.Count} button{(menu.Buttons.Count == 1 ? "" : "s")})##menu:{menu.EntityId}")) editor.Selection.Select(new FlowItem(SceneFlowModel.MenuNodeId(path, menu.EntityId), null));
            if (gui.Button("Add Menu##addMenu"))
            {
                SceneFlowEditor.AddMenu(editor, path, "Menu");
                SceneFlowCache.Invalidate();
            }
        }
    }

    static void DrawRoutes(Gui gui, IEditorContext editor, SceneFlowModel model, FlowScene scene)
    {
        gui.Space();
        gui.Heading("What it loads");
        using (gui.LabelsOnLeft(.3f))
        {
            var target = scene.LoadingTarget;
            if (ProjectScenes.Picker(gui, editor, "Then load", ref target, "The scene to load when nothing else was asked for"))
            {
                SceneFlowEditor.Edit(editor, scene.Path, s => s.Loading.Target = target);
                SceneFlowCache.Invalidate();
            }
            foreach (var (id, destination) in scene.Routes.OrderBy(r => r.Key, StringComparer.OrdinalIgnoreCase).ToList())
            {
                using var _ = gui.Id("route:" + id);
                var chosen = string.IsNullOrWhiteSpace(destination) ? null : destination;
                if (ProjectScenes.Picker(gui, editor, $"Route {id}", ref chosen, "Where this route goes"))
                {
                    SceneFlowEditor.Edit(editor, scene.Path, s => s.Loading.Routes[id] = chosen ?? "");
                    SceneFlowCache.Invalidate();
                }
            }
        }
        if (gui.Button("Add Route"))
        {
            var route = SceneFlowEditor.FreeRoute(scene);
            SceneFlowEditor.Edit(editor, scene.Path, s => s.Loading.Routes[route] = "");
            SceneFlowCache.Invalidate();
        }
        gui.Paragraph("A route is a name a menu button asks for. The loading screen decides which scene that means, so every button can share one screen.", TextTone.Muted);
    }

    static void DrawMenu(Gui gui, IEditorContext editor, SceneFlowModel model, FlowNode node)
    {
        var path = node.ScenePath!;
        var menu = model.Scene(path)?.Menus.FirstOrDefault(m => m.EntityId == node.MenuEntity);
        if (menu is null) { gui.Text("That menu is gone.", TextTone.Muted); return; }

        gui.Heading(menu.Id);
        gui.LabeledValue("Scene", model.Scene(path)?.Name ?? path);

        var key = "menu:" + menu.EntityId;
        var text = Typing.GetValueOrDefault(key, menu.Id);
        using (gui.LabelsOnLeft(.3f))
        {
            if (gui.TextField("Name", ref text, 64)) Typing[key] = text;
            if (gui.ItemDeactivatedAfterEdit && Typing.Remove(key, out var typed))
            {
                SceneFlowEditor.RenameMenu(editor, path, menu.EntityId, typed);
                SceneFlowCache.Invalidate();
            }
        }
        var visible = menu.StartVisible;
        if (gui.Toggle("Shown at start", ref visible) && visible)
        {
            SceneFlowEditor.ShowMenuAtStart(editor, path, menu.EntityId);
            SceneFlowCache.Invalidate();
        }

        gui.Space();
        gui.Heading("Buttons");
        if (menu.Buttons.Count == 0) gui.Text("No buttons yet.", TextTone.Muted);
        foreach (var button in menu.Buttons)
        {
            using var id = gui.Id(button.EntityId.ToString());
            var buttonKey = "button:" + button.EntityId;
            var label = Typing.GetValueOrDefault(buttonKey, button.Text);
            if (gui.TextField("##text", ref label, 64)) Typing[buttonKey] = label;
            if (gui.ItemDeactivatedAfterEdit && Typing.Remove(buttonKey, out var typed))
            {
                SceneFlowEditor.EditButton(editor, path, button.EntityId, b => { b.Text = typed; });
                SceneFlowEditor.Edit(editor, path, scene => { if (scene.Find(button.EntityId) is { } e) e.Name = typed; });
                SceneFlowCache.Invalidate();
            }
            gui.SameLine();
            if (gui.Button("Remove"))
            {
                SceneFlowEditor.DeleteButton(editor, path, button.EntityId);
                SceneFlowCache.Invalidate();
            }
            gui.Text("    " + ButtonSummary(model, button), TextTone.Muted);
        }
        if (gui.Button("Add Button"))
        {
            SceneFlowEditor.AddButton(editor, path, menu.EntityId, "Button");
            SceneFlowCache.Invalidate();
        }
        gui.Paragraph("Drag from a button's dot to a menu, or to a scene, to say what it does.", TextTone.Muted);
    }

    static void DrawMissing(Gui gui, IEditorContext editor, FlowNode node)
    {
        gui.Heading(node.Title);
        gui.Text("There's no scene with this name.", TextTone.Warning);
        gui.Paragraph("Something in the project goes to it. Make the scene, or change what points at it.", TextTone.Muted);
        foreach (var (kind, label) in new[] { (SceneKind.World, "Create a Game Scene"), (SceneKind.Menu, "Create a Menu Scene"), (SceneKind.Loading, "Create a Loading Screen") })
        {
            if (!gui.Button(label)) continue;
            SceneFlowEditor.CreateScene(editor, kind, node.Title);
            SceneFlowCache.Invalidate();
        }
    }

    static string ButtonSummary(SceneFlowModel model, FlowButton button)
    {
        if (!string.IsNullOrWhiteSpace(button.MenuTarget)) return $"shows the {button.MenuTarget} menu";
        if (!string.IsNullOrWhiteSpace(button.SceneTarget))
            return $"goes to {button.SceneTarget}" + (string.IsNullOrWhiteSpace(button.LoadingScene) ? "" : $" through {button.LoadingScene}");
        if (!string.IsNullOrWhiteSpace(button.TransitionId) && !string.IsNullOrWhiteSpace(button.LoadingScene)) return $"asks {button.LoadingScene} for route {button.TransitionId}";
        return "does nothing yet";
    }

    // ---------------------------------------------------------------- links

    static string Describe(SceneFlowModel model, FlowLink link)
    {
        string Name(string id) => model.Node(id)?.Title ?? id;
        var from = model.Node(link.FromNode);
        var origin = from is { Kind: FlowNodeKind.Menu } ? $"{Name(link.FromNode)} menu" : Name(link.FromNode);
        var detail = link.Label is { Length: > 0 } label ? $" ({label})" : "";
        return $"{origin} > {Name(link.ToNode)}{detail}";
    }

    void DrawLink(Gui gui, IEditorContext editor, SceneFlowModel model, FlowLink link)
    {
        gui.Heading("Link");
        gui.Paragraph(Describe(model, link), TextTone.Normal);
        var source = link.Source;

        switch (link.Kind)
        {
            case FlowLinkKind.Start:
                gui.Paragraph("The game starts here.", TextTone.Muted);
                break;

            case FlowLinkKind.MenuAtStart:
                gui.Paragraph("The scene shows this menu when it starts. Choose another with Shown at start on a menu.", TextTone.Muted);
                break;

            case FlowLinkKind.SceneLink when source is { ScenePath: { } path, Entity: { } entity }:
                var scene = model.Scene(path);
                var data = scene?.Links.FirstOrDefault(l => l.EntityId == entity && l.Index == source.Index);
                if (data is null) break;
                var when = (int)data.When;
                using (gui.LabelsOnLeft(.3f))
                {
                    if (gui.Dropdown("When", ref when, WhenNames))
                    {
                        SceneFlowEditor.EditSceneLink(editor, path, entity, source.Index, l => l.When = (SceneLinkTrigger)when);
                        SceneFlowCache.Invalidate();
                    }
                    if (data.When == SceneLinkTrigger.OnStart)
                    {
                        var delay = data.Delay;
                        if (gui.FloatField("Delay (seconds)", ref delay))
                        {
                            SceneFlowEditor.EditSceneLink(editor, path, entity, source.Index, l => l.Delay = MathF.Max(0, delay));
                            SceneFlowCache.Invalidate();
                        }
                    }
                    var via = data.Via;
                    if (ProjectScenes.Picker(gui, editor, "Through", ref via, "Straight there", SceneKind.Loading))
                    {
                        SceneFlowEditor.EditSceneLink(editor, path, entity, source.Index, l => l.Via = via);
                        SceneFlowCache.Invalidate();
                    }
                }
                gui.Paragraph(data.When switch
                {
                    SceneLinkTrigger.OnStart => "Goes by itself when the scene starts: for splash screens and intros.",
                    SceneLinkTrigger.OnClick => "Goes when a button on the same object is clicked.",
                    SceneLinkTrigger.OnTriggerEnter => "Goes when something walks into a trigger on the same object: a door, a level exit. Give the object a Collider set to trigger.",
                    _ => "Goes when a script calls Get<SceneLink>().Go().",
                }, TextTone.Muted);
                break;

            case FlowLinkKind.ButtonScene when source is { ScenePath: { } path, Entity: { } button }:
                var current = model.Scene(path)?.Menus.SelectMany(m => m.Buttons).FirstOrDefault(b => b.EntityId == button);
                using (gui.LabelsOnLeft(.3f))
                {
                    var via = string.IsNullOrWhiteSpace(current?.LoadingScene) ? null : current!.LoadingScene;
                    if (ProjectScenes.Picker(gui, editor, "Through", ref via, "Straight there", SceneKind.Loading))
                    {
                        SceneFlowEditor.EditButton(editor, path, button, b => b.LoadingScene = via ?? "");
                        SceneFlowCache.Invalidate();
                    }
                }
                gui.Paragraph("Pick a loading screen to show while the scene loads, or none to go straight there.", TextTone.Muted);
                break;

            case FlowLinkKind.ButtonRoute:
                gui.Paragraph("The button asks the loading screen for a route; the loading screen says which scene that is. Drag from the route's dot on the loading screen to a scene.", TextTone.Muted);
                break;

            case FlowLinkKind.LoadingRoute or FlowLinkKind.LoadingTarget:
                gui.Paragraph("The loading screen goes here once it has finished.", TextTone.Muted);
                break;

            case FlowLinkKind.LoadingPassThrough:
                gui.Paragraph("This is the second half of a trip through a loading screen. Edit or remove the incoming trip instead.", TextTone.Muted);
                break;
        }

        gui.Space();
        using (gui.Disabled(!SceneFlowEditor.CanDisconnect(link)))
            if (gui.Button("Delete Link"))
            {
                SceneFlowEditor.Disconnect(editor, model, link.Id);
                SceneFlowCache.Invalidate();
                editor.Selection.Select((object?)null);
            }
    }
}
