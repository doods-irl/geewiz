using System.Numerics;
using Geewiz.Core;

namespace Geewiz.Editor.Builtins;

public static class ScenePresentation
{
    public static string Label(SceneKind kind) => kind switch { SceneKind.Menu => "MENU", SceneKind.Loading => "LOADING", _ => "GAME" };
    public static string Symbol(SceneKind kind) => kind switch { SceneKind.Menu => "▣", SceneKind.Loading => "◌", _ => "◆" };
    public static TextTone Tone(SceneKind kind) => kind switch { SceneKind.Menu => TextTone.Success, SceneKind.Loading => TextTone.Warning, _ => TextTone.Accent };
    public static Vector4 Color(SceneKind kind) => kind switch { SceneKind.Menu => new(.35f,.82f,.58f,1), SceneKind.Loading => new(.95f,.68f,.25f,1), _ => new(.38f,.64f,1,1) };
}

public enum SceneFlowNodeType { Entry, Scene, Menu, Button }
public sealed record SceneFlowNode(string Path, string Name, SceneKind Kind, Vector2 Position) { public SceneFlowNodeType Type { get; init; } public string? Scene { get; init; } }
public sealed record SceneFlowEdge(string Source, string Target, string? Via, SceneLinkTrigger Trigger) { public string? Id { get; init; } public bool MenuOnly { get; init; } }

static class FlowEntrypoint
{
    sealed class Data { public string? StartScene { get; set; } }
    static readonly System.Text.Json.JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase };
    public static string? Load(string root)
    {
        var path=Path.Combine(root,"ProjectSettings/Build.json");
        try{return File.Exists(path)?System.Text.Json.JsonSerializer.Deserialize<Data>(File.ReadAllText(path),Json)?.StartScene:null;}
        catch(Exception e) when(e is IOException or System.Text.Json.JsonException){Log.Warning($"Couldn't read the game entrypoint: {e.Message}");return null;}
    }
    public static void Save(string root,string scene)
    {
        var path=Path.Combine(root,"ProjectSettings/Build.json");Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path,System.Text.Json.JsonSerializer.Serialize(new Data{StartScene=scene},Json)+"\n");
    }
}

public static class SceneFlowGraph
{
    public static (IReadOnlyList<SceneFlowNode> Nodes, IReadOnlyList<SceneFlowEdge> Edges) Read(IEditorContext editor, float width = 760)
    {
        var entries=ProjectScenes.List(editor); var nodes=new List<SceneFlowNode>(); var edges=new List<SceneFlowEdge>();
        var rows=new Dictionary<SceneKind,int>(); if(editor.Project.Root is not { } root) return(nodes,edges);
        var start=FlowEntrypoint.Load(root);
        nodes.Add(new("$entry","Game Start",SceneKind.Menu,new Vector2(-260,0)){Type=SceneFlowNodeType.Entry});
        if(!string.IsNullOrWhiteSpace(start)) edges.Add(new("$entry",start,null,SceneLinkTrigger.OnStart){Id="ENTRY"});
        foreach(var entry in entries.OrderBy(s=>s.Kind).ThenBy(s=>s.Name,StringComparer.OrdinalIgnoreCase))
        {
            var row=rows.GetValueOrDefault(entry.Kind); rows[entry.Kind]=row+1;
            var column=entry.Kind switch { SceneKind.Menu=>0,SceneKind.Loading=>1,_=>2 };
            var scenePos=new Vector2(column*520,row*250);
            nodes.Add(new(entry.Path,entry.Name,entry.Kind,scenePos){Type=SceneFlowNodeType.Scene,Scene=entry.Name});
            try
            {
                var scene=SceneFile.Load(Path.Combine(root,entry.Path));
                var menus=scene.All().Select(e=>(Entity:e,Menu:e.Get<UIMenu>())).Where(x=>x.Menu is not null).ToList();
                for(var m=0;m<menus.Count;m++)
                {
                    var(entity,menu)=menus[m]; var menuKey=entry.Path+"#menu:"+menu!.Id; var menuPos=scenePos+new Vector2(190,m*150);
                    nodes.Add(new(menuKey,menu.Id,SceneKind.Menu,menuPos){Type=SceneFlowNodeType.Menu,Scene=entry.Name});
                    if(menu.StartVisible) edges.Add(new(entry.Path,menuKey,null,SceneLinkTrigger.OnStart){MenuOnly=true});
                    var buttons=Descendants(entity).Select(e=>e.Get<UIButton>()).OfType<UIButton>().ToList();
                    for(var b=0;b<buttons.Count;b++)
                    {
                        var button=buttons[b]; var key=menuKey+"#button:"+button.Entity!.Id;
                        nodes.Add(new(key,button.Text,SceneKind.Menu,menuPos+new Vector2(190,b*72)){Type=SceneFlowNodeType.Button,Scene=entry.Name});
                        edges.Add(new(menuKey,key,null,SceneLinkTrigger.OnClick){MenuOnly=true});
                        if(!string.IsNullOrWhiteSpace(button.MenuTarget)) edges.Add(new(key,entry.Path+"#menu:"+button.MenuTarget,null,SceneLinkTrigger.OnClick){MenuOnly=true});
                        else if(!string.IsNullOrWhiteSpace(button.TransitionId)&&!string.IsNullOrWhiteSpace(button.LoadingScene)) edges.Add(new(key,button.LoadingScene,button.LoadingScene,SceneLinkTrigger.OnClick){Id=button.TransitionId});
                    }
                }
                edges.AddRange(scene.All().SelectMany(e=>e.Components.OfType<SceneLink>()).Where(l=>!string.IsNullOrWhiteSpace(l.Target)).Select(l=>new SceneFlowEdge(entry.Name,l.Target,l.Via,l.When){Id=l.TransitionId}));
                if(scene.Kind==SceneKind.Loading)
                {
                    if(!string.IsNullOrWhiteSpace(scene.Loading.Target)) edges.Add(new(entry.Name,scene.Loading.Target!,null,SceneLinkTrigger.OnStart));
                    edges.AddRange(scene.Loading.Routes.Select(r=>new SceneFlowEdge(entry.Name,r.Value,null,SceneLinkTrigger.OnStart){Id=r.Key}));
                }
            }
            catch(Exception e) when(e is IOException or System.Text.Json.JsonException or InvalidDataException) { }
        }
        return(nodes,edges);
    }
    static IEnumerable<Entity> Descendants(Entity root){foreach(var child in root.Children){yield return child;foreach(var nested in Descendants(child))yield return nested;}}
}

[Panel("Scene & Menu Flow",Id="geewiz.sceneFlow",Zone=DockZone.Center,Menu="Window/Scene & Menu Flow",MenuOrder=18,Width=980,Height=680)]
public sealed class SceneFlowPanel:EditorPanel
{
    readonly NodeCanvasState _canvas=new(); string? _entry,_scene,_loading,_destination,_from,_to,_via; string _menu="Main",_button="Button",_targetMenu="",_routeId="1"; int _trigger=(int)SceneLinkTrigger.OnClick;
    protected override void OnGui(Gui gui)
    {
        if(Editor.Project.Root is null){gui.Paragraph("Open a project to see its scene and menu flow.",TextTone.Muted);return;}
        var(nodes,edges)=SceneFlowGraph.Read(Editor,gui.AvailableWidth);
        gui.Text("SCENE",TextTone.Accent);gui.SameLine();gui.Text("→ MENU → BUTTON",TextTone.Success);gui.SameLine();gui.Text("→ ID → LOADING → SCENE",TextTone.Warning);
        gui.Tooltip("Drag nodes. Pan forever in any direction with middle/right drag; scroll to zoom around the pointer.");
        var canvasNodes=nodes.Select(n=>new NodeCanvasNode(n.Path,$"{(n.Type==SceneFlowNodeType.Entry?"▶":n.Type==SceneFlowNodeType.Scene?ScenePresentation.Symbol(n.Kind):n.Type==SceneFlowNodeType.Menu?"▤":"▹")}  {n.Name}",n.Position){Subtitle=n.Type==SceneFlowNodeType.Scene?ScenePresentation.Label(n.Kind):n.Type.ToString().ToUpperInvariant(),Color=n.Type==SceneFlowNodeType.Entry?new Vector4(.9f,.35f,.7f,1):n.Type==SceneFlowNodeType.Scene?ScenePresentation.Color(n.Kind):ScenePresentation.Color(SceneKind.Menu)}).ToList();
        var canvasEdges=edges.Select(e=>new NodeCanvasEdge(Key(nodes,e.Source),Key(nodes,e.Target),e.Id is null?null:"ID "+e.Id,e.MenuOnly?ScenePresentation.Color(SceneKind.Menu):e.Id is not null||e.Via is not null?ScenePresentation.Color(SceneKind.Loading):null)).ToList();
        NodeCanvas.Draw(gui,"##sceneFlowGraph",MathF.Max(300,gui.AvailableSize.Y*.56f),_canvas,canvasNodes,canvasEdges);
        gui.Separator();gui.Heading("Game entrypoint");
        _entry??=FlowEntrypoint.Load(Editor.Project.Root!);
        using(gui.LabelsOnLeft(.22f))ProjectScenes.Picker(gui,Editor,"First scene",ref _entry,"Choose the scene loaded when the game starts");
        using(gui.Disabled(string.IsNullOrWhiteSpace(_entry)))if(gui.Button("Set Game Entrypoint"))SetEntrypoint();
        gui.Separator();gui.Heading("Add menu or button decision");
        using(gui.LabelsOnLeft(.22f)){ProjectScenes.Picker(gui,Editor,"Scene",ref _scene,"Choose scene");gui.TextField("Menu ID",ref _menu,64);gui.TextField("Button",ref _button,64);gui.TextField("Menu target",ref _targetMenu,64);gui.TextField("Route ID",ref _routeId,64);ProjectScenes.Picker(gui,Editor,"Loading",ref _loading,"For cross-scene buttons",SceneKind.Loading);ProjectScenes.Picker(gui,Editor,"Destination",ref _destination,"Scene loaded for this route");}
        using(gui.Disabled(string.IsNullOrWhiteSpace(_scene)||string.IsNullOrWhiteSpace(_menu))){if(gui.Button("Add Menu"))AddMenu();gui.SameLine();if(gui.Button("Add Button Decision"))AddButton();}
        if(gui.Section("Direct scene link",false))
        {
            using(gui.LabelsOnLeft(.22f)){ProjectScenes.Picker(gui,Editor,"From",ref _from,"Choose source scene");ProjectScenes.Picker(gui,Editor,"To",ref _to,"Choose destination scene");ProjectScenes.Picker(gui,Editor,"Via",ref _via,"Direct transition",SceneKind.Loading);gui.Dropdown("When",ref _trigger,["On start","On click","On trigger","From script"]);}
            using(gui.Disabled(string.IsNullOrWhiteSpace(_from)||string.IsNullOrWhiteSpace(_to)))if(gui.Button("Add Scene Link"))AddTransition();
        }
    }
    static string Key(IReadOnlyList<SceneFlowNode> nodes,string value)=>nodes.FirstOrDefault(n=>n.Path==value||n.Name.Equals(value,StringComparison.OrdinalIgnoreCase))?.Path??value;
    void SetEntrypoint(){if(Editor.Project.Root is not { } root||string.IsNullOrWhiteSpace(_entry))return;FlowEntrypoint.Save(root,_entry);Log.Info($"Game entrypoint set to {_entry}.");}
    Scene? LoadSelected(out string full){full="";if(_scene is null||Editor.Project.Root is not { } root)return null;var entry=ProjectScenes.List(Editor).FirstOrDefault(s=>s.Name==_scene||s.Path==_scene);if(entry is null)return null;full=Path.Combine(root,entry.Path);return SceneFile.Load(full);}
    void AddMenu(){var scene=LoadSelected(out var full);if(scene is null)return;var canvas=scene.All().FirstOrDefault(e=>e.Get<Canvas>() is not null)??scene.Create("Canvas");if(canvas.Get<Canvas>() is null)canvas.Add(new Canvas());var menu=scene.Create(_menu.Trim(),canvas);menu.Add(new UIMenu{Id=_menu.Trim(),StartVisible=!scene.All().Any(e=>e.Get<UIMenu>() is not null)});menu.Add(new UIPanel{Size=new Vector2(720,620)});SceneFile.Save(scene,full);AssetUsage.Refresh();}
    void AddButton()
    {
        var scene=LoadSelected(out var full);if(scene is null)return;var menu=scene.All().FirstOrDefault(e=>string.Equals(e.Get<UIMenu>()?.Id,_menu.Trim(),StringComparison.OrdinalIgnoreCase));if(menu is null){Log.Warning($"Add the {_menu} menu first.");return;}
        var button=new UIButton{Text=_button.Trim()};if(!string.IsNullOrWhiteSpace(_targetMenu))button.MenuTarget=_targetMenu.Trim();else
        {if(string.IsNullOrWhiteSpace(_routeId)||string.IsNullOrWhiteSpace(_loading)||string.IsNullOrWhiteSpace(_destination)){Log.Warning("A cross-scene button needs a route ID, loading screen and destination.");return;}button.TransitionId=_routeId.Trim();button.LoadingScene=_loading;var entry=ProjectScenes.List(Editor).FirstOrDefault(s=>s.Name==_loading||s.Path==_loading);if(entry is null||Editor.Project.Root is not { } root)return;var path=Path.Combine(root,entry.Path);var loading=SceneFile.Load(path);loading.Loading.Routes[button.TransitionId]=_destination;SceneFile.Save(loading,path);}
        scene.Create(_button.Trim(),menu).Add(button);SceneFile.Save(scene,full);AssetUsage.Refresh();
    }
    void AddTransition()
    {
        var entry=ProjectScenes.List(Editor).FirstOrDefault(s=>s.Name==_from||s.Path==_from);if(entry is null||_to is null||Editor.Project.Root is not { } root)return;
        var link=new SceneLink{Target=_to,Via=_via,When=(SceneLinkTrigger)_trigger};var path=Path.Combine(root,entry.Path);var scene=SceneFile.Load(path);scene.Create($"To {_to}").Add(link);SceneFile.Save(scene,path);AssetUsage.Refresh();
    }
}
