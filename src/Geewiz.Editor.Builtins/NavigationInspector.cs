using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>The Inspectors for navigation: the surface that says what to bake and for which size of agent, and the agent that walks over it.</summary>
public static class NavigationInspector
{
    [ComponentInspector(typeof(NavMeshSurface))]
    public static void DrawSurface(Gui gui, IEditorContext editor, NavMeshSurface surface, MemberEditor members)
    {
        var all = ReflectionInspector.Members(typeof(NavMeshSurface)).ToDictionary(m => m.Name);
        void Field(string name, float? min = null, float? max = null) => members.Draw(gui, editor, surface, all[name], min: min, max: max);

        Field(nameof(NavMeshSurface.AgentRadius), 0.05f, 5);
        gui.Tooltip("How wide the agents are: the mesh stays this far from walls");
        Field(nameof(NavMeshSurface.AgentHeight), 0.2f, 10);
        gui.Tooltip("How tall they are: places they can't stand up in are left out");
        Field(nameof(NavMeshSurface.MaxSlope), 0, 89);
        gui.Tooltip("The steepest slope they can walk up, in degrees");
        Field(nameof(NavMeshSurface.StepHeight), 0, 2);
        gui.Tooltip("The tallest step they can climb");
        Field(nameof(NavMeshSurface.VoxelSize), 0, 1);
        gui.Tooltip("The grid the ground is sampled on, in metres. 0: a third of the agent's radius. Smaller follows the scenery more closely and takes longer");
        members.Draw(gui, editor, surface, all[nameof(NavMeshSurface.AreaSize)]);
        gui.Tooltip("The width, height and depth of the box round this object that is baked. 0: the whole scene (a big terrain is baked 512 m round this object). A big map is walkable only here");
        if (surface.EffectiveAreaSize is not null)
        {
            if (surface.AreaSize.X <= 0 || surface.AreaSize.Z <= 0) gui.Paragraph($"A large terrain: only {NavMeshSurface.BigTerrainArea:0} m round this object is baked. Set Area Size to change it.", TextTone.Muted);
            members.Draw(gui, editor, surface, all[nameof(NavMeshSurface.Follow)]);
            gui.Tooltip("Keep the ground round every NavAgent (the first eight) baked, in the background, tile by tile, a little ahead of where each is going, and drop the tiles left behind, so the walkable ground goes with the agents over a map of any size");
            Field(nameof(NavMeshSurface.TileSize), 0, 500);
            gui.Tooltip("How wide the square tiles are that a big area is baked in, in metres. 0: 128 voxels. Tiles are baked side by side on every core and the area is rounded out to whole tiles. Smaller tiles follow an agent more closely");
        }
        InspectorDiagrams.Walkable(gui, surface.AgentHeight, surface.AgentRadius, surface.MaxSlope, surface.StepHeight);

        if (surface.Entity?.Scene is { } scene && NavMeshSurface.Of(scene) is { } first && !ReferenceEquals(first, surface))
            gui.Callout("The scene has another NavMeshSurface that comes first; only that one is used.", TextTone.Warning);

        var playing = editor.PlayMode.State != PlayState.Editing;
        var mesh = playing ? NavMesh.Active : surface.Preview;
        if (!playing)
        {
            if (gui.Button("Bake##nav"))
            {
                surface.BakePreview();
                editor.Scenes.MarkDirty(); // redraws the Scene view
            }
            gui.Tooltip("Bakes the ground now, to look at in the Scene view (the game bakes its own when it starts)");
            if (surface.Preview is not null)
            {
                gui.SameLine();
                if (gui.Button("Clear##nav")) surface.Preview = null;
            }
        }
        if (mesh is not null)
            gui.Text($"{mesh.PolygonCount} polygons{(mesh.IsTiled ? $" in {mesh.TileCount} tiles of {mesh.TileWidth:0} m" : "")} · baked in {mesh.BakeMilliseconds:0} ms", TextTone.Muted);
        else if (!playing && surface.PreviewProblem is { } problem) gui.Callout(problem, TextTone.Warning);
        else if (playing) gui.Callout("Nothing was baked: the scene needs ground with a Collider (or a Terrain).", TextTone.Warning);
        gui.Paragraph("Static colliders and terrain make the ground; anything with a Rigidbody, a trigger, or a NavAgent is left out.", TextTone.Muted);
    }

    [ComponentInspector(typeof(NavAgent))]
    public static void DrawAgent(Gui gui, IEditorContext editor, NavAgent agent, MemberEditor members)
    {
        var all = ReflectionInspector.Members(typeof(NavAgent)).ToDictionary(m => m.Name);
        void Field(string name, float? min = null, float? max = null) => members.Draw(gui, editor, agent, all[name], min: min, max: max);

        Field(nameof(NavAgent.Speed), 0, 50);
        Field(nameof(NavAgent.TurnSpeed), 0, 3600);
        Field(nameof(NavAgent.StoppingDistance), 0, 5);
        gui.Tooltip("It counts as arrived when this near the end of its path");
        Field(nameof(NavAgent.BaseOffset), -5, 5);
        gui.Tooltip("How far the object's origin is above its feet: half its height for a capsule with its origin in the middle");
        Field(nameof(NavAgent.FaceMovement));

        if (agent.Entity?.Scene is { } scene && NavMeshSurface.Of(scene) is null)
        {
            gui.Callout("Agents find their way over a navigation mesh, and this scene has no NavMeshSurface to bake one from.", TextTone.Warning);
            if (gui.Button("Add a NavMeshSurface##agent"))
                editor.Selection.Select(editor.Scenes.CreateEntity("Navigation", null, e => e.Add(new NavMeshSurface())));
            gui.Tooltip("Adds an object with a NavMeshSurface: it bakes the scene's static colliders and terrain");
        }

        if (editor.PlayMode.State != PlayState.Editing)
        {
            var tone = agent.State switch { NavAgentState.Moving => TextTone.Accent, NavAgentState.NoPath => TextTone.Warning, _ => TextTone.Muted };
            gui.Text(agent.State switch
            {
                NavAgentState.Moving => $"Walking · {agent.RemainingDistance:0.0} m to go" + (agent.PathStatus == NavPathStatus.Partial ? " (it can only get near)" : ""),
                NavAgentState.Arrived => "Arrived",
                NavAgentState.NoPath => "No path",
                _ => "Idle",
            }, tone);
        }
        gui.Paragraph("From a script: Get<NavAgent>().SetDestination(point) walks there; in a Planner's action, return Get<NavAgent>().MoveTo(point, stopWithin) every frame.", TextTone.Muted);
    }
}
