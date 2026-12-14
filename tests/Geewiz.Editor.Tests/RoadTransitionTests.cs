using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

public class RoadTransitionTests
{
    static Road Add(Scene scene, RoadSurface surface, Vector3 a, Vector3 b, float width = 7)
    {
        var e = new Entity { Name = surface.ToString() };
        e.Add(new Spline { Points = [a,b] });
        var road = new Road { Surface = surface, Width = width };
        e.Add(road);
        scene.Attach(e, null);
        return road;
    }

    static Dictionary<string,float[]> Material(Road road) => road.InstanceLayers().First().Settings.Properties;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SharedEndUsesCommonFinishAndClampsFadeOnShortRoad(bool reverse)
    {
        var scene = new Scene();
        var a = Add(scene, RoadSurface.Asphalt, new(-40,0,0), default);
        var b = Add(scene, RoadSurface.Dirt, reverse ? new(8,0,0) : default, reverse ? default : new(8,0,0));
        a.Tint = new(.7f,.8f,.9f,1);
        var first = Material(a);
        var second = Material(b);
        Assert.Equal(1f, first["EndPaint"][0]);
        var key = reverse ? "End" : "Start";
        Assert.Equal(first["EndFinish"], second[key+"Finish"]);
        Assert.Equal(4f, second[key+"Blend"][1], 3);
        Assert.Equal((float)RoadSurface.Asphalt, second[key+"Blend"][2]);
        b.SurfaceFade = 0;
        Assert.False(Material(a).ContainsKey("EndBlend"));
    }

    [Fact]
    public void ElevatedOrUnconnectedRoadsDoNotSharePaint()
    {
        var scene = new Scene();
        var a = Add(scene, RoadSurface.Asphalt, new(-40,0,0), default);
        Add(scene, RoadSurface.Concrete, new(0,8,0), new(40,8,0));
        Assert.False(Material(a).ContainsKey("EndBlend"));
    }

    [Fact]
    public void JunctionCarriesThroughRoadAndPreservesStopOnSideOnly()
    {
        var scene = new Scene();
        var east = Add(scene, RoadSurface.Asphalt, default, new(40,0,0));
        var west = Add(scene, RoadSurface.Asphalt, new(-40,0,0), default);
        var side = Add(scene, RoadSurface.Concrete, default, new(0,0,-40), 5);
        var entity = new Entity();
        var j = new RoadJunction { ThroughTraffic = true };
        entity.Add(j);
        scene.Attach(entity, null);
        Assert.Equal(RoadSurface.Asphalt, j.MainRoad!.Surface);
        Assert.Equal(-1, Material(east)["StopStart"][0]);
        Assert.Equal(-1, Material(west)["StopEnd"][0]);
        var approach = Material(side);
        Assert.InRange(approach["StartBlend"][0], 1, 30);
        Assert.Equal(approach["StartBlend"][0] + .9f, approach["StopStart"][0], 3);
        side.JunctionPriority = 2;
        j.Rebuild();
        Assert.Same(side, j.MainRoad);
        Assert.Equal(3, j.InstanceLayers().Single().Settings.Properties["Surface"][0]);
        Assert.True(Material(east)["StopStart"][0] > 0);
    }

    [Fact]
    public void InspectorPresetAndSurfaceSplitAreIndividuallyUndoable()
    {
        var editor = new EditorContext();
        var road = SceneCommands.CreateRoad(editor).Get<Road>()!;
        road.Width = 9;
        road.JunctionPriority = 3;
        road.SurfaceFade = 5;
        var gui = new FakeGui { DropdownChoice = { ["Quick setup"] = 3 } };
        RoadInspector.Draw(gui, editor, road, new MemberEditor());
        Assert.Equal((RoadSurface.Dirt, 4f, 1, false), (road.Surface, road.Width, road.Lanes, road.Markings));
        editor.Undo.Undo();
        Assert.Equal((RoadSurface.Asphalt, 9f), (road.Surface, road.Width));
        gui = new FakeGui { SectionsOpen = true, Click = { "Split Road" }, DropdownChoice = { ["After split"] = 3 } };
        RoadInspector.Draw(gui, editor, road, new MemberEditor());
        var other = editor.Scenes.Active.Active<Road>().Single(r => r != road);
        Assert.Equal((RoadSurface.Cobble,9f,3,5f), (other.Surface, other.Width, other.JunctionPriority, other.SurfaceFade));
        editor.Undo.Undo();
        Assert.Single(editor.Scenes.Active.Active<Road>());
        editor.Undo.Redo();
        var saved = SceneFile.Deserialize(SceneFile.Serialize(editor.Scenes.Active));
        Assert.All(saved.Active<Road>(), r => Assert.Equal((3,5f), (r.JunctionPriority,r.SurfaceFade)));
    }

    [Theory]
    [InlineData("Branch left", -1)]
    [InlineData("Branch right", 1)]
    public void SideRoadBuildsAnEditableTAndUndoesTogether(string button, int sign)
    {
        var editor = new EditorContext();
        var scene = editor.Scenes.Active;
        var main = Add(scene, RoadSurface.Asphalt, new(0,0,50), new(0,0,-50));
        var gui = new FakeGui { SectionsOpen = true, Click = { button }, DropdownChoice = { ["Side road"] = 2 } };
        RoadInspector.Draw(gui, editor, main, new MemberEditor());
        var side = scene.Active<Road>().Single(r => r.Surface == RoadSurface.Dirt);
        Assert.True(side.PointAt(side.Length).Point.X * sign > 20);
        var junction = scene.Active<RoadJunction>().Single();
        Assert.True(junction.IsBuilt);
        Assert.Equal(3, junction.Arms.Count);
        Assert.True(junction.ThroughTraffic);
        editor.Undo.Undo();
        Assert.Empty(scene.Active<RoadJunction>());
        Assert.Single(scene.Active<Road>());
        Assert.Equal(100, main.Length, 2);
        editor.Undo.Redo();
        Assert.Equal(3, scene.Active<Road>().Count());
    }

    [Fact]
    public void ClimbingSplineMeetsFlatMouthAtJunctionHeight()
    {
        var scene = new Scene();
        var east = Add(scene, RoadSurface.Asphalt, default, new(40,8,0));
        var west = Add(scene, RoadSurface.Asphalt, default, new(-40,0,0));
        var side = Add(scene, RoadSurface.Dirt, default, new(0,0,40));
        east.Height = west.Height = side.Height = RoadHeight.Spline;
        var entity = new Entity();
        var j = new RoadJunction();
        entity.Add(j);
        scene.Attach(entity,null);
        var frustum = new Frustum(Matrix4x4.CreateOrthographic(1000,1000,-1000,1000));
        var draw = east.InstanceLayers()[0].Field.Visible(frustum, Vector3.Zero, 0)[0];
        var mouth = draw.Mesh.Positions[4] + draw.Worlds[0].Translation;
        Assert.Equal(j.SurfaceY + east.Lift, mouth.Y, 3);
        Assert.Equal(j.MouthOfForTest(j.Arms.Single(a => a.Road == east)), mouth.X, 3);
    }

    [Fact]
    public void DrawingToolKeepsProfileWhenWidthIsOverridden()
    {
        var editor = new EditorContext();
        var design = TerrainDesign.Of(editor);
        design.Mode = DesignMode.Roads;
        design.RoadPreset = 2;
        design.RoadWidth = 5.5f;
        design.RoadFade = 12;
        var road = design.AddRoad([Vector3.Zero,new(40,0,0)]).Get<Road>()!;
        Assert.Equal((RoadSurface.Dirt,5.5f,12f,1), (road.Surface, road.Width, road.SurfaceFade, road.Lanes));
    }

    [Fact]
    public void StackedEndsRemainSeparateInThePlannerJunctionAndGraph()
    {
        var scene = new Scene();
        var a = Add(scene, RoadSurface.Asphalt, new(-60,0,0), default);
        Add(scene, RoadSurface.Asphalt, default, new(60,0,0));
        var high = Add(scene, RoadSurface.Dirt, new(0,12,0), new(0,12,60));
        var plan = RoadConnections.Plan([new RoadPath([new(-60,0,0), default]),
            new RoadPath([default, new(60,0,0)]), new RoadPath([new(0,12,0), new(0,12,60)])]);
        Assert.Empty(plan.Junctions);
        Assert.Equal(0, plan.Mended);
        var entity = new Entity();
        var j = new RoadJunction();
        entity.Add(j);
        scene.Attach(entity, null);
        Assert.Equal(2, j.Arms.Count);
        var graph = RoadGraph.Build(scene);
        Assert.NotSame(graph.NodeOf(a, false), graph.NodeOf(high, true));
    }
}
