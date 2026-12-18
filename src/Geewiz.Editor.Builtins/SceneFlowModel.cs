using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Geewiz.Core;

namespace Geewiz.Editor.Builtins;

/// <summary>How scene kinds look in the flow view.</summary>
public static class ScenePresentation
{
    public static string Label(SceneKind kind) => kind switch { SceneKind.Menu => "MENU", SceneKind.Loading => "LOADING", _ => "GAME" };
    public static string Symbol(SceneKind kind) => kind switch { SceneKind.Menu => "▣", SceneKind.Loading => "◌", _ => "◆" };
    public static TextTone Tone(SceneKind kind) => kind switch { SceneKind.Menu => TextTone.Success, SceneKind.Loading => TextTone.Warning, _ => TextTone.Accent };
    public static Vector4 Color(SceneKind kind) => kind switch { SceneKind.Menu => new(.35f, .82f, .58f, 1), SceneKind.Loading => new(.95f, .68f, .25f, 1), _ => new(.38f, .64f, 1, 1) };
    public static GraphIcon Icon(SceneKind kind) => kind switch { SceneKind.Menu => GraphIcon.Menu, SceneKind.Loading => GraphIcon.Loading, _ => GraphIcon.Scene };
}

public enum FlowNodeKind { Entry, Scene, Menu, Missing }

public enum FlowLinkKind
{
    /// <summary>The game starts in a scene.</summary>
    Start,
    /// <summary>A scene shows a menu when it starts (worked out, not editable).</summary>
    MenuAtStart,
    /// <summary>A SceneLink component goes to another scene.</summary>
    SceneLink,
    /// <summary>A button shows another menu of its own scene.</summary>
    ButtonMenu,
    MenuBack,
    /// <summary>A button loads a scene (maybe through a loading screen).</summary>
    ButtonScene,
    /// <summary>A button asks a loading screen for one of its named routes.</summary>
    ButtonRoute,
    /// <summary>A loading screen's own scene to load.</summary>
    LoadingTarget,
    /// <summary>One of a loading screen's named routes.</summary>
    LoadingRoute,
    /// <summary>The second half of a direct trip through a loading screen; derived from its owning link.</summary>
    LoadingPassThrough,
}

/// <summary>A scene's summary for the flow view: just what the flow needs, read once per change of the file.</summary>
public sealed class FlowScene
{
    public required string Path { get; init; }
    public required string Name { get; init; }
    public SceneKind Kind { get; init; }
    public string? LoadingTarget { get; init; }
    public IReadOnlyDictionary<string, string> Routes { get; init; } = new Dictionary<string, string>();
    public IReadOnlyList<FlowMenu> Menus { get; init; } = [];
    public IReadOnlyList<FlowSceneLink> Links { get; init; } = [];
}

public sealed record FlowMenu(Guid EntityId, string Id, bool StartVisible, IReadOnlyList<FlowButton> Buttons, string Back = "", bool Navigable = true);

public sealed record FlowButton(Guid EntityId, string Text, string MenuTarget, string SceneTarget, string TransitionId, string LoadingScene);

public sealed record FlowSceneLink(Guid EntityId, int Index, string Target, string? Via, string? TransitionId, SceneLinkTrigger When, float Delay);

/// <summary>A node of the flow: what it is and which ports it has.</summary>
public sealed class FlowNode
{
    public required string Id { get; init; }
    public FlowNodeKind Kind { get; init; }
    public required string Title { get; init; }
    public string Subtitle { get; init; } = "";
    public SceneKind SceneKind { get; init; }

    /// <summary>For scene and menu nodes: the scene's project-relative path.</summary>
    public string? ScenePath { get; init; }

    /// <summary>For menu nodes: the menu's object in the scene.</summary>
    public Guid? MenuEntity { get; init; }

    public bool StartVisible { get; init; }
    public List<GraphPort> Inputs { get; } = [];
    public List<GraphPort> Outputs { get; } = [];
    public List<string> Lines { get; } = [];
}

public sealed record FlowLink(string Id, FlowLinkKind Kind, string FromNode, string FromPort, string ToNode, string ToPort, string? Label = null)
{
    /// <summary>Drawn dashed in the colour of a loading screen: the trip goes through one.</summary>
    public bool ThroughLoading => Via is not null;

    /// <summary>The loading screen (its scene path) the trip goes through, if any.</summary>
    public string? Via { get; init; }

    public bool Broken { get; init; }

    /// <summary>Where in the scene files this link comes from, so it can be changed or removed.</summary>
    public FlowLinkSource Source { get; init; }
}

/// <summary>The scene file, and inside it the object (a SceneLink's or a button's) or route a link is made from.</summary>
public readonly record struct FlowLinkSource(string? ScenePath, Guid? Entity = null, int Index = 0, string? Route = null);

public sealed record FlowIssue(string Message, string? NodeId = null);

/// <summary>
/// The project's scenes and how they lead to each other: scene links, menu buttons, loading screens, the game's first scene.
/// Read from the scene files (and the open scene as it is right now), so it always matches what the game would do.
/// </summary>
public sealed class SceneFlowModel
{
    public const string EntryId = "$entry";

    public IReadOnlyList<FlowNode> Nodes { get; private init; } = [];
    public IReadOnlyList<FlowLink> Links { get; private init; } = [];
    public IReadOnlyList<FlowIssue> Issues { get; private init; } = [];
    public IReadOnlyList<FlowScene> Scenes { get; private init; } = [];
    public string? StartScene { get; private init; }

    public FlowNode? Node(string id) => Nodes.FirstOrDefault(n => n.Id == id);
    public FlowScene? Scene(string path) => Scenes.FirstOrDefault(s => s.Path == path);
    public FlowLink? Link(string id) => Links.FirstOrDefault(l => l.Id == id);

    /// <summary>The scene a name ("Level 2") or path means, or null.</summary>
    public string? Resolve(string? nameOrPath) =>
        string.IsNullOrWhiteSpace(nameOrPath) ? null
        : Scenes.FirstOrDefault(s => s.Path == nameOrPath)?.Path ?? Scenes.FirstOrDefault(s => string.Equals(s.Name, nameOrPath, StringComparison.OrdinalIgnoreCase))?.Path;

    public static string MenuNodeId(string scenePath, Guid menuEntity) => $"{scenePath}#menu:{menuEntity}";
    public static string ButtonPort(Guid buttonEntity) => $"button:{buttonEntity}";

    // ---------------------------------------------------------------- reading

    static readonly Dictionary<string, (DateTime Stamp, FlowScene Scene)> Cache = new(StringComparer.Ordinal);

    /// <summary>A cheap fingerprint of what the flow depends on, to know when to <see cref="Read"/> again.</summary>
    public static string Stamp(IEditorContext editor)
    {
        if (editor.Project.Root is not { } root) return "";
        var builder = new System.Text.StringBuilder();
        foreach (var scene in ProjectScenes.List(editor))
            builder.Append(scene.Path).Append(File.GetLastWriteTimeUtc(Path.Combine(root, scene.Path)).Ticks).Append(';');
        builder.Append(File.GetLastWriteTimeUtc(Path.Combine(root, FlowFiles.BuildFile)).Ticks);
        return builder.ToString();
    }

    public static SceneFlowModel Read(IEditorContext editor)
    {
        if (editor.Project.Root is not { } root) return new SceneFlowModel();
        var scenes = new List<FlowScene>();
        foreach (var entry in ProjectScenes.List(editor))
        {
            var full = Path.Combine(root, entry.Path);
            // The scene open in the editor is read from memory: its changes aren't in the file until saved.
            if (editor.Scenes.Path == entry.Path) { scenes.Add(Summarize(entry.Path, editor.Scenes.Active)); continue; }

            var stamp = File.GetLastWriteTimeUtc(full);
            if (Cache.TryGetValue(full, out var cached) && cached.Stamp == stamp) { scenes.Add(cached.Scene); continue; }
            try
            {
                var summary = Summarize(entry.Path, SceneFile.Load(full));
                Cache[full] = (stamp, summary);
                scenes.Add(summary);
            }
            catch (Exception e) when (e is IOException or JsonException or InvalidDataException)
            {
                Log.Warning($"Scene flow: couldn't read {entry.Path}: {e.Message}");
                scenes.Add(new FlowScene { Path = entry.Path, Name = entry.Name, Kind = entry.Kind });
            }
        }
        return Build(scenes, FlowFiles.LoadStart(root));
    }

    static FlowScene Summarize(string path, Scene scene)
    {
        var menus = new List<FlowMenu>();
        foreach (var entity in scene.All())
        {
            if (entity.Get<UIMenu>() is not { } menu) continue;
            var buttons = entity.SelfAndDescendants().Where(e => e != entity).Select(e => e.Get<UIButton>()).OfType<UIButton>()
                .Select(b => new FlowButton(b.Entity!.Id, b.Text, b.MenuTarget ?? "", b.SceneTarget ?? "", b.TransitionId ?? "", b.LoadingScene ?? "")).ToList();
            menus.Add(new FlowMenu(entity.Id, menu.Id, menu.StartVisible, buttons, menu.BackMenu, menu.Navigable && menu.Enabled));
        }
        var links = new List<FlowSceneLink>();
        foreach (var entity in scene.All())
        {
            var index = 0;
            foreach (var link in entity.Components.OfType<SceneLink>())
            {
                if (!string.IsNullOrWhiteSpace(link.Target)) links.Add(new FlowSceneLink(entity.Id, index, link.Target, link.Via, link.TransitionId, link.When, link.Delay));
                index++;
            }
        }
        return new FlowScene
        {
            Path = path,
            Name = System.IO.Path.GetFileNameWithoutExtension(path),
            Kind = scene.Kind,
            LoadingTarget = scene.Loading.Target,
            Routes = new Dictionary<string, string>(scene.Loading.Routes, StringComparer.OrdinalIgnoreCase),
            Menus = menus,
            Links = links,
        };
    }

    /// <summary>Builds the model from scene summaries and the start scene (a path or name).</summary>
    public static SceneFlowModel Build(IReadOnlyList<FlowScene> scenes, string? start)
    {
        var nodes = new List<FlowNode>();
        var links = new List<FlowLink>();
        var issues = new List<FlowIssue>();
        var probe = new SceneFlowModel { Scenes = scenes };
        var startPath = probe.Resolve(start);
        var missing = new Dictionary<string, FlowNode>(StringComparer.OrdinalIgnoreCase);

        string TargetNode(string name)
        {
            if (probe.Resolve(name) is { } path) return path;
            if (!missing.TryGetValue(name, out var ghost))
            {
                ghost = new FlowNode { Id = "?" + name, Kind = FlowNodeKind.Missing, Title = name, Subtitle = "NO SUCH SCENE" };
                ghost.Inputs.Add(new GraphPort("in", "in", PortSide.Input));
                missing[name] = ghost;
                issues.Add(new FlowIssue($"Something goes to \"{name}\", but there's no scene with that name.", ghost.Id));
            }
            return ghost.Id;
        }

        void AddTravel(string id, FlowLinkKind kind, string fromNode, string fromPort, string target, string? viaName, string? label, FlowLinkSource source)
        {
            if (string.IsNullOrWhiteSpace(viaName))
            {
                links.Add(new FlowLink(id, kind, fromNode, fromPort, target, "in", label) { Broken = target.StartsWith('?'), Source = source });
                return;
            }

            var via = TargetNode(viaName);
            var throughLabel = (string.IsNullOrWhiteSpace(label) ? "" : label + " ") + $"via {viaName}";
            links.Add(new FlowLink(id, kind, fromNode, fromPort, via, "in", throughLabel)
                { Via = via, Broken = via.StartsWith('?'), Source = source });
            if (via.StartsWith('?')) return;

            var passPort = "pass:" + id;
            if (nodes.FirstOrDefault(n => n.Id == via) is { } loading && loading.Outputs.All(p => p.Id != passPort))
                loading.Outputs.Add(new GraphPort(passPort, "then load", PortSide.Output, MaxLinks: 1));
            links.Add(new FlowLink(id + ":after-loading", FlowLinkKind.LoadingPassThrough, via, passPort, target, "in", "loaded")
                { Broken = target.StartsWith('?') });
        }

        var entry = new FlowNode { Id = EntryId, Kind = FlowNodeKind.Entry, Title = "Game Start", Subtitle = "WHERE PLAY BEGINS" };
        entry.Outputs.Add(new GraphPort("start", "first scene", PortSide.Output, MaxLinks: 1));
        nodes.Add(entry);
        if (start is { Length: > 0 })
        {
            if (startPath is null) issues.Add(new FlowIssue($"The game starts in \"{start}\", but there's no scene with that name.", EntryId));
            else links.Add(new FlowLink("start", FlowLinkKind.Start, EntryId, "start", startPath, "in"));
        }
        else issues.Add(new FlowIssue("No first scene is chosen: drag from Game Start to a scene.", EntryId));

        foreach (var scene in scenes)
        {
            var node = new FlowNode { Id = scene.Path, Kind = FlowNodeKind.Scene, Title = scene.Name, Subtitle = ScenePresentation.Label(scene.Kind), SceneKind = scene.Kind, ScenePath = scene.Path };
            node.Inputs.Add(new GraphPort("in", "in", PortSide.Input));
            if (scene.Kind == SceneKind.Loading)
            {
                node.Outputs.Add(new GraphPort("default", "then load", PortSide.Output, MaxLinks: 1));
                foreach (var route in scene.Routes.OrderBy(r => r.Key, StringComparer.OrdinalIgnoreCase))
                    node.Outputs.Add(new GraphPort($"route:{route.Key}", $"route {route.Key}", PortSide.Output, MaxLinks: 1));
            }
            else
            {
                node.Outputs.Add(new GraphPort("next", "go to", PortSide.Output));
                if (scene.Menus.Count > 0) node.Outputs.Add(new GraphPort("menu", "start menu", PortSide.Output));
            }
            if (scene.Menus.Count > 0) node.Lines.Add($"{scene.Menus.Count} menu{(scene.Menus.Count == 1 ? "" : "s")}");
            if (startPath == scene.Path) node.Lines.Add("game starts here");
            nodes.Add(node);

            foreach (var menu in scene.Menus)
            {
                var menuNode = new FlowNode
                {
                    Id = MenuNodeId(scene.Path, menu.EntityId), Kind = FlowNodeKind.Menu, Title = menu.Id, Subtitle = scene.Name,
                    SceneKind = SceneKind.Menu, ScenePath = scene.Path, MenuEntity = menu.EntityId, StartVisible = menu.StartVisible,
                };
                menuNode.Inputs.Add(new GraphPort("show", "shown", PortSide.Input));
                foreach (var button in menu.Buttons)
                    menuNode.Outputs.Add(new GraphPort(ButtonPort(button.EntityId), string.IsNullOrWhiteSpace(button.Text) ? "(button)" : button.Text, PortSide.Output, MaxLinks: 1));
                if (menu.Navigable) menuNode.Outputs.Add(new GraphPort("back", "Escape / Back", PortSide.Output, MaxLinks: 1));
                if (menu.Buttons.Count == 0) menuNode.Lines.Add("no buttons yet");
                nodes.Add(menuNode);
                if (menu.StartVisible) links.Add(new FlowLink($"menu:{menuNode.Id}", FlowLinkKind.MenuAtStart, scene.Path, "menu", menuNode.Id, "show", "at start"));
            }
        }

        foreach (var scene in scenes)
        {
            foreach (var link in scene.Links)
            {
                var target = TargetNode(link.Target);
                AddTravel($"link:{scene.Path}:{link.EntityId}:{link.Index}", FlowLinkKind.SceneLink, scene.Path, "next", target, link.Via,
                    When(link), new FlowLinkSource(scene.Path, link.EntityId, link.Index));
            }

            foreach (var menu in scene.Menus)
            {
                var menuNodeId = MenuNodeId(scene.Path, menu.EntityId);
                if (menu.Navigable && !string.IsNullOrWhiteSpace(menu.Back))
                {
                    var back = scene.Menus.FirstOrDefault(m => string.Equals(m.Id, menu.Back, StringComparison.OrdinalIgnoreCase));
                    if (back == null || back == menu) issues.Add(new FlowIssue($"Choose a valid Back destination for {menu.Id}.", menuNodeId));
                    else links.Add(new FlowLink($"back:{menuNodeId}", FlowLinkKind.MenuBack, menuNodeId, "back",
                        MenuNodeId(scene.Path, back.EntityId), "show", "Back") { Source = new FlowLinkSource(scene.Path, menu.EntityId) });
                }
                foreach (var button in menu.Buttons)
                {
                    var port = ButtonPort(button.EntityId);
                    var id = $"button:{scene.Path}:{button.EntityId}";
                    if (!string.IsNullOrWhiteSpace(button.MenuTarget))
                    {
                        var target = scene.Menus.FirstOrDefault(m => string.Equals(m.Id, button.MenuTarget, StringComparison.OrdinalIgnoreCase));
                        if (target is null) issues.Add(new FlowIssue($"Button \"{button.Text}\" shows the menu \"{button.MenuTarget}\", which isn't in {scene.Name}.", menuNodeId));
                        else links.Add(new FlowLink(id, FlowLinkKind.ButtonMenu, menuNodeId, port, MenuNodeId(scene.Path, target.EntityId), "show") { Source = new FlowLinkSource(scene.Path, button.EntityId) });
                    }
                    else if (!string.IsNullOrWhiteSpace(button.SceneTarget))
                    {
                        var target = TargetNode(button.SceneTarget);
                        AddTravel(id, FlowLinkKind.ButtonScene, menuNodeId, port, target, button.LoadingScene, null,
                            new FlowLinkSource(scene.Path, button.EntityId));
                    }
                    else if (!string.IsNullOrWhiteSpace(button.TransitionId) && !string.IsNullOrWhiteSpace(button.LoadingScene))
                    {
                        var target = TargetNode(button.LoadingScene);
                        links.Add(new FlowLink(id, FlowLinkKind.ButtonRoute, menuNodeId, port, target, "in", $"route {button.TransitionId}") { Via = probe.Resolve(button.LoadingScene), Broken = target.StartsWith('?'), Source = new FlowLinkSource(scene.Path, button.EntityId, Route: button.TransitionId) });
                    }
                }
            }

            if (scene.Kind != SceneKind.Loading) continue;
            if (!string.IsNullOrWhiteSpace(scene.LoadingTarget))
                links.Add(new FlowLink($"default:{scene.Path}", FlowLinkKind.LoadingTarget, scene.Path, "default", TargetNode(scene.LoadingTarget!), "in") { Broken = probe.Resolve(scene.LoadingTarget) is null, Source = new FlowLinkSource(scene.Path) });
            foreach (var route in scene.Routes.OrderBy(r => r.Key, StringComparer.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(route.Value))
                {
                    issues.Add(new FlowIssue($"{scene.Name}: route \"{route.Key}\" doesn't lead anywhere yet.", scene.Path));
                    continue;
                }
                links.Add(new FlowLink($"route:{scene.Path}:{route.Key}", FlowLinkKind.LoadingRoute, scene.Path, $"route:{route.Key}", TargetNode(route.Value), "in", route.Key) { Broken = probe.Resolve(route.Value) is null, Source = new FlowLinkSource(scene.Path, Route: route.Key) });
            }
            if (string.IsNullOrWhiteSpace(scene.LoadingTarget) && scene.Routes.Count == 0)
                issues.Add(new FlowIssue($"{scene.Name} is a loading screen with nothing to load: set what it loads next, or give it routes.", scene.Path));
        }
        nodes.AddRange(missing.Values);

        // Scenes the game never gets to: follow everything from the start (a scene brings its menus, a trip brings its loading screen).
        var next = links.GroupBy(l => l.FromNode).ToDictionary(g => g.Key, g => g.SelectMany(l => l.Via is null ? [l.ToNode] : new[] { l.ToNode, l.Via }).ToList());
        foreach (var scene in scenes)
        {
            if (!next.TryGetValue(scene.Path, out var list)) next[scene.Path] = list = [];
            list.AddRange(scene.Menus.Select(m => MenuNodeId(scene.Path, m.EntityId)));
        }
        var reached = new HashSet<string>();
        var queue = new Queue<string>();
        queue.Enqueue(EntryId);
        while (queue.Count > 0)
        {
            var id = queue.Dequeue();
            if (!reached.Add(id)) continue;
            if (next.TryGetValue(id, out var following)) foreach (var n in following) queue.Enqueue(n);
        }
        if (startPath is not null)
            foreach (var scene in scenes.Where(s => !reached.Contains(s.Path) && s.Kind != SceneKind.Loading))
                issues.Add(new FlowIssue($"{scene.Name} is never reached from the start.", scene.Path));

        return new SceneFlowModel { Scenes = scenes, Nodes = nodes, Links = links, Issues = issues, StartScene = startPath };
    }

    static string When(FlowSceneLink link) => link.When switch
    {
        SceneLinkTrigger.OnStart => link.Delay > 0 ? $"after {link.Delay:0.#}s" : "on start",
        SceneLinkTrigger.OnClick => "on click",
        SceneLinkTrigger.OnTriggerEnter => "on trigger",
        _ => "from script",
    };
}

/// <summary>The files the flow view keeps beside the scenes: the game's first scene, and where nodes were put.</summary>
public static class FlowFiles
{
    public const string BuildFile = "ProjectSettings/Build.json";
    public const string LayoutFile = "ProjectSettings/SceneFlow.json";

    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public static string? LoadStart(string root)
    {
        var path = Path.Combine(root, BuildFile);
        try
        {
            return File.Exists(path) && JsonNode.Parse(File.ReadAllText(path)) is JsonObject obj ? (string?)obj["startScene"] : null;
        }
        catch (Exception e) when (e is IOException or JsonException)
        {
            Log.Warning($"Couldn't read the game's first scene: {e.Message}");
            return null;
        }
    }

    /// <summary>Sets the game's first scene (null clears it). Other settings in the file are left as they are.</summary>
    public static void SaveStart(string root, string? scene)
    {
        var path = Path.Combine(root, BuildFile);
        JsonObject obj;
        try { obj = File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? new JsonObject() : new JsonObject(); }
        catch (JsonException) { obj = new JsonObject(); }
        if (scene is null) obj.Remove("startScene"); else obj["startScene"] = scene;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, obj.ToJsonString(Indented) + "\n");
    }

    /// <summary>Where the user put the nodes, by node id.</summary>
    public static Dictionary<string, Vector2> LoadPositions(string root)
    {
        var positions = new Dictionary<string, Vector2>(StringComparer.Ordinal);
        var path = Path.Combine(root, LayoutFile);
        try
        {
            if (!File.Exists(path) || JsonNode.Parse(File.ReadAllText(path)) is not JsonObject obj || obj["nodes"] is not JsonObject nodes) return positions;
            foreach (var (id, value) in nodes)
                if (value is JsonArray { Count: 2 } pair && (float?)pair[0] is { } x && (float?)pair[1] is { } y) positions[id] = new Vector2(x, y);
        }
        catch (Exception e) when (e is IOException or JsonException or InvalidOperationException or FormatException)
        {
            Log.Warning($"Couldn't read the scene flow layout: {e.Message}");
        }
        return positions;
    }

    public static void SavePositions(string root, IReadOnlyDictionary<string, Vector2> positions)
    {
        var nodes = new JsonObject();
        foreach (var (id, at) in positions.OrderBy(p => p.Key, StringComparer.Ordinal)) nodes[id] = new JsonArray(MathF.Round(at.X), MathF.Round(at.Y));
        var path = Path.Combine(root, LayoutFile);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, new JsonObject { ["nodes"] = nodes }.ToJsonString(Indented) + "\n");
    }
}

/// <summary>Where nodes go when nobody put them anywhere: columns by how many steps from the start, so the flow reads left to right.</summary>
public static class FlowLayout
{
    const float ColumnGap = 110, RowGap = 36;

    public static Dictionary<string, Vector2> Auto(SceneFlowModel model, Func<FlowNode, (float Width, float Height)> size)
    {
        var layer = new Dictionary<string, int>();
        var order = new List<string>();
        var outgoing = model.Links.GroupBy(l => l.FromNode).ToDictionary(g => g.Key, g => g.Select(l => l.ToNode).ToList());
        void Walk(string root, int depth)
        {
            var queue = new Queue<(string Id, int Depth)>();
            queue.Enqueue((root, depth));
            while (queue.Count > 0)
            {
                var (id, d) = queue.Dequeue();
                if (layer.ContainsKey(id)) continue;
                layer[id] = d;
                order.Add(id);
                if (outgoing.TryGetValue(id, out var next)) foreach (var n in next) queue.Enqueue((n, d + 1));
            }
        }

        Walk(SceneFlowModel.EntryId, 0);
        // Whatever the start doesn't reach goes after it, in its own flow from its own first node.
        var incoming = model.Links.Select(l => l.ToNode).ToHashSet();
        foreach (var node in model.Nodes.Where(n => !layer.ContainsKey(n.Id) && !incoming.Contains(n.Id) && n.Kind != FlowNodeKind.Menu)
                     .OrderBy(n => n.SceneKind).ThenBy(n => n.Title, StringComparer.OrdinalIgnoreCase))
            Walk(node.Id, 0);
        foreach (var node in model.Nodes.Where(n => !layer.ContainsKey(n.Id) && n.Kind != FlowNodeKind.Menu)) Walk(node.Id, 0);
        // A menu nothing leads to sits right after its scene.
        foreach (var node in model.Nodes.Where(n => !layer.ContainsKey(n.Id) && n.Kind == FlowNodeKind.Menu))
            Walk(node.Id, node.ScenePath is { } scene && layer.TryGetValue(scene, out var depth) ? depth + 1 : 0);
        foreach (var node in model.Nodes.Where(n => !layer.ContainsKey(n.Id))) Walk(node.Id, 0);

        var sizes = model.Nodes.ToDictionary(n => n.Id, size);
        var columns = layer.GroupBy(p => p.Value).OrderBy(g => g.Key)
            .Select(g => g.Select(p => p.Key).OrderBy(id => order.IndexOf(id)).ToList()).ToList();

        // Fewer crossings: within a column, things go near what leads to them (their average place in the column before), a few sweeps over.
        var forward = model.Links.Where(l => layer.TryGetValue(l.FromNode, out var a) && layer.TryGetValue(l.ToNode, out var b) && a < b).ToList();
        for (var sweep = 0; sweep < 4; sweep++)
        {
            for (var c = 1; c < columns.Count; c++)
            {
                var previous = columns[c - 1];
                float Centre(string id)
                {
                    var from = forward.Where(l => l.ToNode == id).Select(l => previous.IndexOf(l.FromNode)).Where(i => i >= 0).ToList();
                    return from.Count == 0 ? float.MaxValue : (float)from.Average();
                }
                var keyed = columns[c].Select((id, i) => (Id: id, Centre: Centre(id), Original: i)).ToList();
                columns[c] = [.. keyed.OrderBy(k => k.Centre == float.MaxValue ? 1 : 0).ThenBy(k => k.Centre).ThenBy(k => k.Original).Select(k => k.Id)];
            }
        }

        var result = new Dictionary<string, Vector2>();
        var x = 0f;
        foreach (var ids in columns)
        {
            var y = 0f;
            foreach (var id in ids)
            {
                result[id] = new Vector2(x, y);
                y += sizes[id].Height + RowGap;
            }
            x += ids.Max(id => sizes[id].Width) + ColumnGap;
        }
        return result;
    }
}
