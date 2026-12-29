using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>The Terrain tab's design view: landforms, the top-down map, and rivers, roads and lakes drawn on it.</summary>
public class TerrainDesignTests
{
    static (EditorContext Editor, Terrain Terrain, TerrainDesign Design) Setup(float ground = 20)
    {
        var editor = new EditorContext();
        var entity = new Entity { Name = "Land" };
        var terrain = new Terrain { Size = new Vector3(400, 100, 400) };
        entity.Add(terrain);
        editor.Scenes.Active.Attach(entity, null);
        terrain.Flatten(ground);
        return (editor, terrain, TerrainDesign.Of(editor));
    }

    /// <summary>What the tab's panels share: they see the editor through their extension's own context.</summary>
    static TerrainDesign DesignOf(EditorPanel panel) =>
        TerrainDesign.Of((IEditorContext)typeof(EditorPanel).GetProperty("Editor", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(panel)!);

    static float At(Terrain terrain, float x, float z) => terrain.HeightAtLocal(x, z);

    [Theory]
    [InlineData(Landform.Mountain, 1)]
    [InlineData(Landform.Mesa, 1)]
    [InlineData(Landform.Crater, -1)]
    public void ALandform_ChangesTheGroundWithinItsReach_AndNowhereElse(Landform kind, int way)
    {
        var (_, terrain, _) = Setup(40);
        Assert.True(TerrainLandforms.Stamp(terrain, kind, [Vector3.Zero], 60, 30, ruggedness: 0) > 100);
        Assert.True((At(terrain, 0, 0) - 40) * way > 15, $"{At(terrain, 0, 0)} at the middle");
        Assert.Equal(40, At(terrain, 150, 150), 0.1f);
        Assert.Equal(40, At(terrain, 0, 100), 0.1f);
        if (kind == Landform.Crater) Assert.True(At(terrain, 55, 0) > 43, "no rim");
        if (kind == Landform.Mesa) Assert.Equal(At(terrain, 0, 0), At(terrain, 30, 0), 0.5f);   // a flat top
    }

    [Fact]
    public void ARidge_AndAValley_FollowTheLineDrawn()
    {
        var (_, terrain, _) = Setup(40);
        List<Vector3> line = [new(-120, 0, 0), new(0, 0, 0), new(0, 0, 120)];
        TerrainLandforms.Stamp(terrain, Landform.Ridge, line, 30, 20, ruggedness: 0);
        Assert.True(At(terrain, -60, 0) > 55 && At(terrain, 0, 60) > 55);
        Assert.Equal(40, At(terrain, -60, 60), 0.1f);
        TerrainLandforms.Stamp(terrain, Landform.Valley, [new(80, 0, -120), new(160, 0, -120)], 30, 20, ruggedness: 0);
        Assert.Equal(20, At(terrain, 120, -120), 0.5f);
    }

    [Fact]
    public void ClickingTheMap_StampsALandform_AsOneUndoStep()
    {
        var (editor, terrain, design) = Setup();
        design.Mode = DesignMode.Shape;
        design.Shape = ShapeTool.Mountain;
        Assert.False(design.Brushing);
        design.Click(design.OnGround(Vector2.Zero));
        Assert.True(At(terrain, 0, 0) > 50);
        editor.Undo.Undo();
        Assert.Equal(20, At(terrain, 0, 0), 0.1f);
    }

    [Fact]
    public void ARiver_IsMadeFromTheClicks_LaidOnTheGround_WithItsChannelCut()
    {
        var (editor, terrain, design) = Setup(30);
        design.Mode = DesignMode.Water;
        design.Water = WaterTool.River;
        design.Click(design.OnGround(new Vector2(-100, -100)));
        Assert.False(design.Finish());                                    // one point is no line
        design.Click(design.OnGround(new Vector2(0, 0)));
        design.Click(design.OnGround(new Vector2(100, 80)));
        Assert.True(design.Finish());
        Assert.Empty(design.Pending);
        var river = Assert.Single(editor.Scenes.Active.All().Select(e => e.Get<River>()).OfType<River>());
        var spline = river.Entity!.Get<Spline>()!;
        Assert.Equal(3, spline.Points.Count);
        Assert.Equal(0, spline.WorldPoint(1).X, 0.01f);
        Assert.True(At(terrain, 0, 0) < 29, $"no channel: {At(terrain, 0, 0)}");
        Assert.Same(river.Entity, editor.Selection.Active);
        Assert.Same(terrain, design.Terrain);                             // still designing the terrain with the river selected
    }

    [Fact]
    public void ARoad_IsMadeFromTheClicks_AndItsPointsMoveAndDeleteWithUndo()
    {
        var (editor, _, design) = Setup();
        design.Mode = DesignMode.Roads;
        design.Road = RoadTool.Road;
        foreach (var at in new[] { new Vector2(-100, 0), new Vector2(0, 40), new Vector2(100, 0) }) design.Click(design.OnGround(at));
        design.Finish();
        var entity = Assert.Single(design.Lines());
        Assert.Equal(7, entity.Get<Road>()!.Width);
        var spline = entity.Get<Spline>()!;
        var before = spline.Points.ToList();
        var middle = spline.Points.Count / 2;                              // the second click: points are added between clicks
        design.MovePoint(spline, middle, new Vector2(0, -60));
        design.RecordPoints(spline, "Move Path Point", before);
        Assert.Equal(-60, spline.WorldPoint(middle).Z, 0.01f);
        editor.Undo.Undo();
        Assert.InRange(spline.WorldPoint(middle).Z, 30, 41);
        var count = spline.Points.Count;
        Assert.True(count > 3);
        Assert.True(design.DeletePoint(spline, 1));
        Assert.Equal(count - 1, spline.Points.Count);
        editor.Undo.Undo();
        Assert.Equal(count, spline.Points.Count);
        while (spline.Points.Count > 2) design.DeletePoint(spline, 1);
        Assert.False(design.DeletePoint(spline, 0));                      // a path keeps two
    }

    [Fact]
    public void ALake_ClickedOnOpenGround_GetsABasinDug()
    {
        var (editor, terrain, design) = Setup(30);
        design.Mode = DesignMode.Water;
        design.Water = WaterTool.Lake;
        design.Click(design.OnGround(new Vector2(20, 20)));
        var lake = Assert.Single(editor.Scenes.Active.All().Select(e => e.Get<WaterBody>()).OfType<WaterBody>());
        Assert.True(At(terrain, 20, 20) < lake.Level - 1, $"ground {At(terrain, 20, 20)}, water {lake.Level}");
    }

    [Fact]
    public void ChangingSubTabOrTool_DropsAHalfDrawnLine_AndTheBrushFollowsTheTool()
    {
        var (_, _, design) = Setup();
        design.Mode = DesignMode.Roads;
        design.Click(Vector3.Zero);
        design.Mode = DesignMode.Shape;
        Assert.Empty(design.Pending);
        design.Shape = ShapeTool.Smooth;
        design.SyncBrush();
        Assert.True(TerrainTools.Active);
        Assert.Equal(TerrainTool.Smooth, TerrainTools.Tool);
        design.Mode = DesignMode.Beyond;
        design.SyncBrush();
        Assert.False(TerrainTools.Active);
    }

    [Fact]
    public void ABrushHeldByTheTab_GoesOffWhenTheTabStopsShowing()
    {
        TerrainTools.Hold(true);
        Assert.True(TerrainTools.Active);
        Thread.Sleep(600);
        Assert.False(TerrainTools.Active);
        TerrainTools.Active = true;                                       // the Inspector's switch stays on
        Thread.Sleep(600);
        Assert.True(TerrainTools.Active);
        TerrainTools.Active = false;
    }

    [Fact]
    public void TheMapFrame_ZoomsAboutThePointer_AndGoesBackAndForth()
    {
        var frame = MapFrame.Showing(new Vector2(100, -50), 1000, new Vector2(800, 600));
        var at = new Vector2(600, 100);
        var held = frame.ToWorld(at);
        var closer = frame.Zoomed(0.5f, at);
        Assert.Equal(frame.MetresPerPixel / 2, closer.MetresPerPixel, 4);
        Assert.Equal(held.X, closer.ToWorld(at).X, 2);
        Assert.Equal(held.Y, closer.ToWorld(at).Y, 2);
        Assert.Equal(new Vector2(400, 300), frame.ToCanvas(new Vector2(100, -50)));
        Assert.Equal(200, DesignMap.ContourInterval(3000));
        Assert.Equal(0, DesignMap.ContourInterval(0));
        Assert.Equal(200, DesignMap.ScaleLength(2));
    }

    [Fact]
    public void TheMap_ShowsWaterWhereItIs_AndTheCarriedOnLandDimmer_AndNothingOffTheLand()
    {
        var (editor, terrain, _) = Setup(20);
        var sea = new Entity { Name = "Pond" };
        sea.Transform.Position = new Vector3(0, 30, 0);
        sea.Add(new Water { Size = new Vector2(100, 100) });
        editor.Scenes.Active.Attach(sea, null);
        var frame = new MapFrame(Vector2.Zero, 10, new Vector2(100, 100));       // 1 km across
        Vector3 Pixel(byte[] pixels, float x, float z)
        {
            var p = frame.ToCanvas(new Vector2(x, z));
            var i = ((int)p.Y * 100 + (int)p.X) * 4;
            return new Vector3(pixels[i], pixels[i + 1], pixels[i + 2]);
        }
        var bare = DesignMap.Pixels(editor.Scenes.Active, frame, 100, 100, contours: false);
        Assert.True(Pixel(bare, 0, 0).Z > Pixel(bare, 0, 0).X * 1.5f, "the pond isn't blue");
        var land = Pixel(bare, 150, 150);
        var off = Pixel(bare, 400, 400);
        Assert.True(land.Length() > off.Length() * 2);
        terrain.ContinueBeyondEdges = true;
        var carried = Pixel(DesignMap.Pixels(editor.Scenes.Active, frame, 100, 100, contours: false), 400, 400);
        Assert.True(carried.Length() > off.Length() * 1.5f && carried.Length() < land.Length() * 1.1f, $"{carried} against {land} and {off}");
    }

    [Fact]
    public void DraggingMovesTheMap_UntilABrushIsPicked()
    {
        var (editor, terrain, _) = Setup();
        new Geewiz.Editor.Host.Extensions.ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
        var map = (TerrainMapPanel)editor.Panels.Open("geewiz.terrain.map");
        var design = DesignOf(map);
        FakeGui Draw(CanvasInput input, Action<FakeGui>? also = null)
        {
            var gui = new FakeGui { Interaction = input };
            also?.Invoke(gui);
            map.OnGui(gui);
            return gui;
        }
        void Drag(Vector2 from, Vector2 to)
        {
            Draw(new(true, from, default, true, false, false, 0, default) { LeftPressed = true });
            for (var i = 1; i <= 4; i++)
            {
                Thread.Sleep(15);                                          // a brush works by the time that passes
                Draw(new(true, Vector2.Lerp(from, to, i / 4f), (to - from) / 4, true, false, false, 0, default));
            }
            Draw(new(true, to, default, false, false, false, 0, default) { LeftReleased = true });
        }
        float[] Heights() => [.. Enumerable.Range(0, 400).Select(i => At(terrain, i % 20 * 8 - 80, i / 20 * 8 - 80))];

        Draw(default);
        var before = Heights();
        design.Mode = DesignMode.Shape;
        var held = map.Frame.ToWorld(new Vector2(60, 60));
        Drag(new Vector2(60, 60), new Vector2(110, 90));
        Assert.True(Vector2.Distance(held, map.Frame.ToWorld(new Vector2(110, 90))) < 0.01f, "what was taken hold of is under the pointer");
        Assert.Equal(before, Heights());

        // A tool that clicks: a drag still only moves the map, and a click places.
        design.Mode = DesignMode.Roads;
        design.Road = RoadTool.Road;
        var centre = map.Frame.Centre;
        Drag(new Vector2(110, 90), new Vector2(60, 60));
        Assert.NotEqual(centre, map.Frame.Centre);
        Assert.Empty(design.Pending);
        centre = map.Frame.Centre;
        Drag(new Vector2(100, 100), new Vector2(102, 101));
        Assert.Single(design.Pending);
        Assert.Equal(centre, map.Frame.Centre);

        // The brush, picked on the map's own switch: now a drag sculpts and the map stays.
        design.Mode = DesignMode.Shape;
        Draw(default, g => g.Segments[""] = 1);
        Assert.True(design.Brushing);
        var over = map.Frame.ToCanvas(Vector3.Zero);
        Drag(over, over + new Vector2(5, 0));
        Assert.Equal(centre, map.Frame.Centre);
        Assert.NotEqual(before, Heights());
        design.Moving = true;
        design.Shape = design.Shape;                                       // picking the brush it was on already
        Assert.True(design.Brushing);
    }

    [Fact]
    public void TheTerrainTools_HaveAPageForEachKindOfWork()
    {
        var (editor, _, _) = Setup();
        new Geewiz.Editor.Host.Extensions.ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
        var panel = editor.Panels.Open("geewiz.terrain.tools");
        var design = DesignOf(panel);
        foreach (var mode in Enum.GetValues<DesignMode>())
        {
            var label = TerrainWorkflow.Steps.Single(s => s.Mode == mode).Label;
            var gui = new FakeGui { Pages = { ["terrain"] = label } };
            panel.OnGui(gui);
            Assert.Equal(TerrainWorkflow.Steps.Select(s => s.Label), gui.Navs["terrain"].Select(i => i.Label).ToArray());
            Assert.Equal(mode, design.Mode);
            Assert.Contains(label, gui.Drawn);
        }
    }

    [Fact]
    public void TheTerrainTab_HasItsToolsItsMapAndThe3DView()
    {
        var tab = new Geewiz.Editor.Host.Layout.WorkspaceTabs().Tabs.Single(t => t.Id == "terrain");
        Assert.Equal(["geewiz.terrain.tools", "geewiz.terrain.map", "geewiz.scene"], tab.Regions.Select(r => r.PanelId).ToArray());
        var editor = new EditorContext();
        new Geewiz.Editor.Host.Extensions.ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
        Assert.IsType<TerrainToolsPanel>(editor.Panels.Host("geewiz.terrain.tools"));
        Assert.IsType<TerrainMapPanel>(editor.Panels.Host("geewiz.terrain.map"));
    }
}

/// <summary>Rivers simulated from a spring, roads routed between two points, and mending a terrain's edges.</summary>
public class RiverAndRoadTests
{
    static (Scene Scene, Terrain Terrain) Land(Func<float, float, float> height, float size = 600)
    {
        var scene = new Scene();
        var entity = new Entity { Name = "Land" };
        var terrain = new Terrain { Size = new Vector3(size, 200, size) };
        entity.Add(terrain);
        scene.Attach(entity, null);
        var n = terrain.Resolution;
        for (var z = 0; z < n; z++)
            for (var x = 0; x < n; x++) terrain.SetHeightAtGrid(x, z, height(((float)x / (n - 1) - 0.5f) * size, ((float)z / (n - 1) - 0.5f) * size));
        terrain.Refresh();
        return (scene, terrain);
    }

    [Fact]
    public void ARiverRunsDownhill_FindingTheValley_AndWideningAsItGoes()
    {
        // A valley running towards +x, its floor along z = 0 and falling that way.
        var (_, terrain) = Land((x, z) => 60 - x * 0.1f + MathF.Abs(z) * 0.3f);
        var course = RiverSimulation.Trace(terrain, new Vector3(-250, 0, 150), meander: 0)!;
        Assert.NotNull(course);
        Assert.True(course.Points[^1].X > 260, $"ends at {course.Points[^1]}");
        Assert.True(MathF.Abs(course.Points[^1].Z) < 30, "never found the valley floor");
        for (var i = 1; i < course.Points.Count; i++) Assert.True(course.Points[i].Y <= course.Points[i - 1].Y + 1e-3f, "water climbs");
        for (var i = 1; i < course.Widths.Count; i++) Assert.True(course.Widths[i] >= course.Widths[i - 1]);
        Assert.True(course.Widths[^1] > course.Widths[0] * 1.3f);
        Assert.Empty(course.Lakes);
        Assert.False(course.ReachesWater);
        Assert.True(RiverSimulation.Trace(terrain, new Vector3(-250, 0, 150), sea: 45, meander: 0)!.ReachesWater);
        Assert.Null(RiverSimulation.Trace(terrain, new Vector3(900, 0, 0)));
    }

    [Fact]
    public void AHollowOnTheWay_IsFilled_ThenSpiltFrom()
    {
        var (_, terrain) = Land((x, z) => 60 - x * 0.08f + MathF.Abs(z) * 0.3f - 25 * MathF.Exp(-(x * x + z * z) / 3000));
        var course = RiverSimulation.Trace(terrain, new Vector3(-250, 0, 0))!;
        var lake = Assert.Single(course.Lakes);
        Assert.InRange(lake.Centre.X, -40, 40);
        Assert.True(lake.Depth > 5);
        Assert.True(course.Points[^1].X > 260, "it never got past the hollow");
    }

    [Fact]
    public void ARouteUpASteepHill_SwitchesBack_AndKeepsToTheGrade()
    {
        // A face rising 120 m over 240 m (50%): far steeper than a road may climb.
        var (_, terrain) = Land((x, z) => 20 + Math.Clamp((x + 120) * 0.5f, 0, 120));
        var route = RoadRouter.Find(terrain, new Vector3(-220, 0, 0), new Vector3(220, 0, 0), maxGrade: 0.12f, earthworks: 3)!;
        Assert.NotNull(route);
        Assert.Equal(0.12f, route.GradeAllowed, 4);
        Assert.True(route.Steepest <= 0.125f, $"{route.Steepest:P0} len {route.Length:0} :: " + string.Join(" ", route.Points.Select(p => $"({p.X:0},{p.Z:0},{p.Y:0})")));
        Assert.True(route.Length > 120 / 0.12f, $"{route.Length:0} m is too short to climb 120 m");
        var turns = 0;
        var way = 0;
        for (var i = 1; i < route.Points.Count; i++)
        {
            var dz = route.Points[i].Z - route.Points[i - 1].Z;
            if (MathF.Abs(dz) < 4) continue;
            if (way != 0 && Math.Sign(dz) != way) turns++;
            way = Math.Sign(dz);
        }
        Assert.True(turns >= 2, $"{turns} switchbacks");
        Assert.Equal(-220, route.Points[0].X, 0.5f);
        Assert.Equal(220, route.Points[^1].X, 0.5f);
    }

    [Fact]
    public void ARoute_CrestsASmallRise_ButGoesRoundATallOne_AndRoundWater()
    {
        var (_, low) = Land((x, z) => 40 + 3 * MathF.Exp(-(x * x) / 400));
        var over = RoadRouter.Find(low, new Vector3(-200, 0, 0), new Vector3(200, 0, 0), maxGrade: 0.1f, earthworks: 5)!;
        Assert.True(over.Length < 420, $"{over.Length}");
        var (_, tall) = Land((x, z) => 40 + 80 * MathF.Exp(-(x * x + z * z) / 3000));
        var round = RoadRouter.Find(tall, new Vector3(-200, 0, 0), new Vector3(200, 0, 0), maxGrade: 0.08f, earthworks: 3)!;
        Assert.True(round.Points.Max(p => MathF.Abs(p.Z)) > 45, "it went over the top");
        var dry = RoadRouter.Find(low, new Vector3(-200, 0, 0), new Vector3(200, 0, 0), wet: p => MathF.Abs(p.X) < 15 && p.Z < 100)!;
        Assert.True(dry.Points.Where(p => MathF.Abs(p.X) < 15).All(p => p.Z > 90), "it drove through the water");
    }

    [Fact]
    public void MendingEdges_FillsTheGrooveRoundATerrain()
    {
        var (_, terrain) = Land((x, z) => 50 - 30 * Math.Clamp((MathF.Max(MathF.Abs(x), MathF.Abs(z)) - 285) / 15, 0, 1));
        Assert.True(terrain.HeightAtLocal(299.9f, 0) < 25);
        Assert.True(TerrainLandforms.MendEdges(terrain, 24) > 100);
        Assert.Equal(50, terrain.HeightAtLocal(299.9f, 0), 1f);
        Assert.Equal(50, terrain.HeightAtLocal(-297, 297), 1f);
        Assert.Equal(50, terrain.HeightAtLocal(0, 0), 0.1f);
    }

    [Fact]
    public void GeneratedLand_HasNoMoatRoundIt()
    {
        var settings = TerrainSimulationSettings.For(TerrainStyle.CanyonDesert, 7);
        settings.Resolution = 129;
        var map = TerrainSimulator.Run(settings);
        float Mean(int ring)
        {
            var (sum, count) = (0f, 0);
            for (var i = ring; i < 129 - ring; i++)
            {
                sum += map.Height[i, ring] + map.Height[i, 128 - ring] + map.Height[ring, i] + map.Height[128 - ring, i];
                count += 4;
            }
            return sum / count;
        }
        Assert.True(Mean(0) > Mean(8) - 0.08f, $"the border stands at {Mean(0):0.00}, just inside at {Mean(8):0.00}");
        settings.Margin = 0;
        var moated = TerrainSimulator.Run(settings);
        Assert.True(Mean(0) > moated.Height.Data.Take(129).Average() + 0.1f, "no different from before");
    }
}

/// <summary>A road placed on rough ground never has the ground coming up through it.</summary>
public class RoadBeddingTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ARoadDrawnOverRoughGround_HasNoGroundComingThroughIt(bool shape)
    {
        var editor = new EditorContext();
        var entity = new Entity { Name = "Land" };
        var terrain = new Terrain { Size = new Vector3(400, 100, 400) };
        entity.Add(terrain);
        editor.Scenes.Active.Attach(entity, null);
        var n = terrain.Resolution;
        for (var z = 0; z < n; z++)
            for (var x = 0; x < n; x++) terrain.SetHeightAtGrid(x, z, 30 + 5 * MathF.Sin(x * 0.31f) * MathF.Cos(z * 0.23f) + 3 * MathF.Sin((x + z) * 0.57f));
        terrain.Refresh();
        var design = TerrainDesign.Of(editor);
        design.GradeRoads = shape;
        var road = design.AddRoad([new Vector3(-150, 0, -60), new Vector3(10, 0, 40), new Vector3(150, 0, -20)]).Get<Road>()!;
        Thread.Sleep(130);
        var half = road.Width / 2 + road.Shoulder;
        var worst = float.MinValue;
        for (var d = 8f; d < road.Length - 8; d += 1.7f)
        {
            var (point, direction) = road.PointAt(d);
            var right = Vector3.Normalize(Vector3.Cross(direction, Vector3.UnitY));
            for (var across = -half; across <= half; across += half / 4)
            {
                var at = point + right * across;
                worst = MathF.Max(worst, terrain.HeightAt(at) - (point.Y + road.Lift));
            }
        }
        Assert.True(worst < 0.04f, $"the ground stands {worst:0.00} m above the road");
    }
}

/// <summary>Rivers branch as water does, and lakes form where it collects.</summary>
public class RiverNetworkTests
{
    static (Scene Scene, Terrain Terrain) Land(Func<float, float, float> height)
    {
        var scene = new Scene();
        var entity = new Entity { Name = "Land" };
        var terrain = new Terrain { Size = new Vector3(1000, 200, 1000) };
        entity.Add(terrain);
        scene.Attach(entity, null);
        var n = terrain.Resolution;
        for (var z = 0; z < n; z++)
            for (var x = 0; x < n; x++) terrain.SetHeightAtGrid(x, z, height(((float)x / (n - 1) - 0.5f) * 1000, ((float)z / (n - 1) - 0.5f) * 1000));
        terrain.Refresh();
        return (scene, terrain);
    }

    // A main valley along z = 0 falling towards +x, with side valleys every 250 m running down into it.
    static float Valleys(float x, float z)
    {
        var side = MathF.Abs(MathF.IEEERemainder(x, 250));
        return 80 - x * 0.05f + MathF.Abs(z) * 0.12f + MathF.Min(side, 60) * 0.18f * Math.Clamp(MathF.Abs(z) / 80, 0, 1);
    }

    [Fact]
    public void TributariesJoinTheMainStream_DownTheirOwnValleys_MeetingIt()
    {
        var (_, terrain) = Land(Valleys);
        var alone = RiverSimulation.Trace(terrain, new Vector3(-450, 0, 20), meander: 0, branching: 0)!;
        Assert.Empty(alone.Branches);
        var course = RiverSimulation.Trace(terrain, new Vector3(-450, 0, 20), meander: 0, branching: 0.8f)!;
        Assert.True(course.Branches.Count >= 4, $"{course.Branches.Count} branches");
        var all = course.Branches.Where(b => b.Order == 1).Select(b => b.Points).ToList();
        Assert.True(all.Count >= 4);
        foreach (var branch in course.Branches)
        {
            for (var i = 1; i < branch.Points.Count; i++) Assert.True(branch.Points[i].Y <= branch.Points[i - 1].Y + 1e-3f, "water climbs");
            var end = new Vector2(branch.Points[^1].X, branch.Points[^1].Z);
            var near = course.Branches.Where(b => b.Order == branch.Order - 1).Select(b => b.Points).Append(course.Points)
                .Min(line => Enumerable.Range(1, line.Count - 1).Min(i => TerrainLandforms.Distance(end, [new Vector2(line[i - 1].X, line[i - 1].Z), new Vector2(line[i].X, line[i].Z)])));
            Assert.True(near < 20, $"a branch of order {branch.Order} stops {near:0} m short of what it joins");
            Assert.True(branch.Widths[^1] <= course.Widths[^1]);
        }
        Assert.Contains(course.Branches, b => b.Points[0].Z > 100);
        Assert.Contains(course.Branches, b => b.Points[0].Z < -100);      // from both sides
        var more = RiverSimulation.Trace(terrain, new Vector3(-450, 0, 20), meander: 0, branching: 0.2f)!;
        Assert.True(more.Branches.Count <= course.Branches.Count);
    }

    [Fact]
    public void Lakes_FillWhatTheGroundHolds_AsFarAsTheRainWould()
    {
        var (_, terrain) = Land((x, z) => 60 - x * 0.03f + MathF.Abs(z) * 0.1f - 20 * MathF.Exp(-(x * x + z * z) / 8000));
        var wet = LakeSimulation.Find(terrain, rain: 1, dig: false);
        var lake = Assert.Single(wet);
        Assert.False(lake.Dug);
        Assert.InRange(lake.Lake.Centre.X, -60, 60);
        Assert.True(lake.Lake.Depth > 3);
        var dry = LakeSimulation.Find(terrain, rain: 0.05f, dig: false);
        Assert.True(dry.Count == 0 || dry[0].Lake.Area < lake.Lake.Area);
        Assert.Empty(LakeSimulation.Find(terrain, rain: 0));
    }

    [Fact]
    public void WhereTheGroundHoldsNone_LakesAreDugOnLevelGroundThatWaterReaches()
    {
        var (_, terrain) = Land((x, z) => 60 - x * 0.02f + MathF.Abs(z) * 0.1f);
        var sites = LakeSimulation.Find(terrain, rain: 1, most: 3);
        Assert.NotEmpty(sites);
        Assert.All(sites, s => Assert.True(s.Dug));
        Assert.All(sites, s => Assert.True(MathF.Abs(s.Lake.Centre.Z) < 80, "not where the water gathers"));
    }

    [Fact]
    public void FromTheMap_ASpringMakesAWholeSystem_AndLakesReplaceThoseMadeBefore()
    {
        var editor = new EditorContext();
        var (_, made) = Land(Valleys);
        var entity = made.Entity!;
        entity.Scene!.Detach(entity);
        editor.Scenes.Active.Attach(entity, null);
        var design = TerrainDesign.Of(editor);
        design.Branching = 0.8f;
        var river = design.RunRiver(new Vector3(-450, 0, 20))!;
        Assert.True(river.Children.Count >= 4, $"{river.Children.Count} children; {design.Report}");
        Assert.All(river.Children, c => Assert.NotNull(c.Get<River>()));
        var child = river.Children[0];
        Assert.True(Vector3.Distance(child.Get<Spline>()!.WorldPoint(0), child.Transform.WorldPosition()) < 1);

        design.Rain = 1;
        var first = design.AddLakes(made);
        Assert.Equal(first, editor.Scenes.Active.All().Count(e => e.Name == TerrainDesign.GeneratedLake));
        var again = design.AddLakes(made);      // (it now sees the basins the first pass dug, so the count may differ)
        Assert.Equal(again, editor.Scenes.Active.All().Count(e => e.Name == TerrainDesign.GeneratedLake));   // the old ones are gone
    }
}

/// <summary>Forests and grass spread, instead of being sprinkled.</summary>
public class ForestSimulationTests
{
    static (EditorContext Editor, Terrain Terrain) Land()
    {
        var editor = new EditorContext();
        var entity = new Entity { Name = "Land" };
        var terrain = new Terrain { Size = new Vector3(600, 100, 600) };
        entity.Add(terrain);
        editor.Scenes.Active.Attach(entity, null);
        var n = terrain.Resolution;
        for (var z = 0; z < n; z++)
            for (var x = 0; x < n; x++) terrain.SetHeightAtGrid(x, z, 30 + 6 * MathF.Sin(x * 0.11f) * MathF.Cos(z * 0.08f) + (x > n * 3 / 4 ? (x - n * 3 / 4) * 3.5f : 0));
        terrain.Refresh();
        return (editor, terrain);
    }

    static readonly PlantSpecies[] Kinds =
    [
        new("Oak", 5, 18, 4, 40, -100, 1000, 32, 0.6f, 0.4f),
        new("Pine", 4, 16, 4, 35, -100, 1000, 40, 0.3f, 0.3f),
    ];

    /// <summary>How unevenly things are spread: the variance of the counts in squares over their mean (about 1 for a random sprinkle, more for clumps).</summary>
    static float Unevenness(IEnumerable<Vector2> points, int squares = 12)
    {
        var counts = new int[squares * squares];
        foreach (var p in points) counts[Math.Clamp((int)((p.Y + 300) / 600 * squares), 0, squares - 1) * squares + Math.Clamp((int)((p.X + 300) / 600 * squares), 0, squares - 1)]++;
        var mean = (float)counts.Average();
        return counts.Average(c => (c - mean) * (c - mean)) / mean;
    }

    [Fact]
    public void AForest_StandsInClumps_KeepsRoomBetweenTrunks_AndStaysWhereItCanGrow()
    {
        var (_, terrain) = Land();
        var ground = new GrowingGround(terrain);
        var grown = ForestSimulation.Grow(ground, Kinds, years: 18, founders: 40, seed: 3, open: p => p.Y < 200);
        Assert.True(grown.Count > 200, $"{grown.Count} plants");
        var random = new Random(1);
        var sprinkle = Enumerable.Range(0, grown.Count).Select(_ => new Vector2(random.NextSingle() * 600 - 300, random.NextSingle() * 600 - 300));
        var (forest, even) = (Unevenness(grown.Select(g => g.At)), Unevenness(sprinkle));
        Assert.True(forest > even * 4, $"{forest:0.0} against {even:0.0} for a sprinkle");
        Assert.All(grown, g => Assert.True(g.At.Y < 200 && ground.At(g.At)!.Value.Slope <= Kinds[g.Species].MaxSlope));
        for (var i = 0; i < 100; i++)
            Assert.True(grown.Where(o => o != grown[i]).Min(o => Vector2.Distance(o.At, grown[i].At)) > 1.5f, "two trunks in one place");
        Assert.Equal(grown, ForestSimulation.Grow(ground, Kinds, years: 18, founders: 40, seed: 3, open: p => p.Y < 200));
        Assert.NotEqual(grown, ForestSimulation.Grow(ground, Kinds, years: 18, founders: 40, seed: 4, open: p => p.Y < 200));
        Assert.True(ForestSimulation.Grow(ground, Kinds, years: 18, founders: 40, seed: 3, most: 100).Count <= 100);
    }

    [Fact]
    public void Meadows_SpreadInColonies_AndNotWhereTheGroundIsBad()
    {
        var cover = ForestSimulation.Meadow(p => p.X < 50 ? 1 : 0, new Vector2(0, 0), new Vector2(100, 100), 64, seed: 2);
        var good = Enumerable.Range(0, cover.Length).Where(i => i % 64 < 30).Select(i => cover[i]).ToList();
        var bad = Enumerable.Range(0, cover.Length).Where(i => i % 64 > 34).Select(i => cover[i]).ToList();
        Assert.True(good.Average() > 0.2f, $"{good.Average():0.00}");
        Assert.True(bad.Average() < 0.02f);
        Assert.True(good.Count(v => v < 0.15f || v > 0.6f) > good.Count / 3, "an even haze, not colonies and gaps");
    }

    [Fact]
    public void RegrowthProtectsPaintedTreesAndUndoRestoresGeneratedCrowns()
    {
        var (editor, terrain) = Land();
        var design = TerrainDesign.Of(editor);
        design.ForestYears = 8;
        design.GrowForest(terrain);
        var layer = design.TreeLayer!;
        var manual = new ScatterInstance(0, Vector3.Zero, Quaternion.Identity, 1);
        layer.Items.Add(manual);
        var before = layer.Items.Items.Where(i => i.ForestGenerated).ToArray();
        Assert.NotEmpty(before);
        var count = design.GrowForest(terrain);
        Assert.Equal(count + 1, layer.Items.Count);
        Assert.Contains(manual, layer.Items.Items);
        editor.Undo.Undo();
        Assert.Equal(before, layer.Items.Items.Where(i => i.ForestGenerated));
        Assert.Contains(manual, layer.Items.Items);
    }

    [Fact]
    public void FromTheTab_AForestReplacesTheTreesWithUndo_AndMeadowsSetTheGrass()
    {
        var (editor, terrain) = Land();
        var design = TerrainDesign.Of(editor);
        design.ForestYears = 14;
        var count = design.GrowForest(terrain);
        Assert.True(count > 100);
        var layer = design.TreeLayer!;
        Assert.Equal(count, layer.Items.Count);
        Assert.All(layer.Items.Items.Take(50), i => Assert.True(i.Position.Y <= terrain.HeightAt(i.Position) + 0.01f));
        var again = design.GrowForest(terrain);
        Assert.Equal(again, layer.Items.Count);
        editor.Undo.Undo();
        Assert.Equal(count, layer.Items.Count);

        design.GrassClustering = 0.9f;
        var grass = design.GrowMeadows(terrain);
        Assert.Equal(0.9f, grass.Clustering);
        Assert.Same(grass, design.GrowMeadows(terrain));
        Thread.Sleep(130);
        _ = grass.InstanceLayers();
        var covers = Enumerable.Range(0, 400).Select(i => grass.CoverAt(i % 20 * 25 - 240, i / 20 * 25 - 240)).ToList();
        Assert.Contains(covers, c => c < 0.2f);
        Assert.Contains(covers, c => c > 0.8f);
    }
}

/// <summary>A river's width follows the water and the shape of the ground, and the water wears the land.</summary>
public class RiverWaterTests
{
    static Terrain Land(Func<float, float, float> height)
    {
        var scene = new Scene();
        var entity = new Entity { Name = "Land" };
        var terrain = new Terrain { Resolution = 257, Size = new Vector3(512, 100, 512) };
        entity.Add(terrain);
        scene.Attach(entity, null);
        var n = terrain.Resolution;
        for (var z = 0; z < n; z++)
            for (var x = 0; x < n; x++) terrain.SetHeightAtGrid(x, z, height(((float)x / (n - 1) - 0.5f) * 512, ((float)z / (n - 1) - 0.5f) * 512));
        terrain.Refresh();
        return terrain;
    }

    static List<Vector3> Along(Terrain terrain) => [.. Enumerable.Range(0, 41).Select(i => -200 + i * 10f).Select(x => new Vector3(x, terrain.HeightAt(new Vector3(x, 0, 0)), 0))];

    [Fact]
    public void ItNarrowsInAGully_SpreadsOnTheFlat_AndGrowsWithTheWater()
    {
        // West of the middle a steep-sided slot; east of it a broad, nearly level floor.
        var terrain = Land((x, z) => 40 - x * 0.02f + MathF.Abs(z) * (x < 0 ? 0.9f : 0.02f));
        var reaches = RiverHydraulics.Solve(terrain, Along(terrain), 8, 8);
        float Width(float from, float to) => reaches.Where(r => r.At.X > from && r.At.X < to).Average(r => r.Width);
        float Depth(float from, float to) => reaches.Where(r => r.At.X > from && r.At.X < to).Average(r => r.Depth);
        Assert.True(Width(40, 180) > Width(-180, -40) * 1.8f, $"{Width(40, 180):0.0} m on the flat, {Width(-180, -40):0.0} m in the slot");
        Assert.True(Depth(-180, -40) > Depth(40, 180) * 1.5f);
        var more = RiverHydraulics.Solve(terrain, Along(terrain), 40, 40);
        Assert.True(more.Average(r => r.Width) > reaches.Average(r => r.Width) * 1.2f);
        var growing = RiverHydraulics.Solve(terrain, Along(terrain), 0.5f, 30);
        Assert.True(growing[^5].Width > growing[5].Width);
        Assert.All(reaches, r => Assert.True(r.Width > 0 && r.Depth > 0 && r.Speed > 0 && float.IsFinite(r.Speed)));
    }

    [Fact]
    public void Erosion_WearsTheLandAlongTheStream_AndLeavesTheRestAlone()
    {
        var terrain = Land((x, z) => 60 - x * 0.12f + MathF.Abs(z) * 0.2f + 1.5f * MathF.Sin(x * 0.07f) * MathF.Sin(z * 0.09f));
        var before = Along(terrain).Select(p => p.Y).ToList();
        var far = terrain.HeightAt(new Vector3(0, 0, 220));
        Assert.Equal(0, HydraulicErosion.Run(terrain, [Along(terrain)], 0));
        Assert.True(HydraulicErosion.Run(terrain, [Along(terrain)], 1) > 500);
        var after = Along(terrain).Select(p => p.Y).ToList();
        Assert.True(before.Zip(after, (b, a) => b - a).Average() > 0.5f, "the channel wasn't cut");
        Assert.All(before.Zip(after), pair => Assert.True(MathF.Abs(pair.First - pair.Second) <= 10.1f));
        Assert.Equal(far, terrain.HeightAt(new Vector3(0, 0, 220)), 0.05f);
        Assert.All(Enumerable.Range(0, 500), i => Assert.True(float.IsFinite(terrain.HeightAtGrid(i % 257, i * 7 % 257))));
    }
}
