using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>Junctions and the road network: finding the arms, rounding the corners, trimming the roads, stop lines, snapping, grading, cutting a road in two, and routes across the graph.</summary>
public class RoadJunctionTests
{
    static Entity Add(Scene scene, string name, Vector3 position, params Component[] components)
    {
        var entity = new Entity { Name = name };
        entity.Transform.Position = position;
        foreach (var c in components) entity.Add(c);
        scene.Attach(entity, null);
        return entity;
    }

    static Road Line(Scene scene, string name, Action<Road>? setup, params Vector3[] points)
    {
        var road = new Road { Width = 7, Shoulder = 1, Detail = 1 };
        setup?.Invoke(road);
        Add(scene, name, Vector3.Zero, new Spline { Points = [.. points] }, road);
        return road;
    }

    /// <summary>A T: an east-west road cut in two at the middle, and a side road coming in from the south (+Z) to the same place. All along level ground at the origin.</summary>
    static (Scene Scene, Road West, Road East, Road South, RoadJunction Junction) TJunction(Action<Road>? setup = null, float y = 0)
    {
        var scene = new Scene { Name = "T" };
        var through = Line(scene, "Through", setup, new Vector3(-60, y, 0), new Vector3(0, y, 0), new Vector3(60, y, 0));
        var east = through.Split(60)!;
        var south = Line(scene, "Side", setup, new Vector3(0, y, 50), new Vector3(0, y, 25), new Vector3(0, y, 0));
        var junction = new RoadJunction();
        Add(scene, "Junction", new Vector3(0, y, 0), junction);
        return (scene, through, east, south, junction);
    }

    static Road[] Roads(Scene scene) => [.. scene.All().Select(e => e.Get<Road>()).OfType<Road>()];

    static (Vector3[] Positions, Vector2[] Uvs) Pieces(Road road)
    {
        var draws = road.InstanceLayers().Single().Field.Visible(new Frustum(Matrix4x4.CreateOrthographic(100_000, 100_000, -100_000, 100_000)), Vector3.Zero, 0).ToArray();
        return ([.. draws.SelectMany(d => d.Mesh.Positions.Select(p => p + d.Worlds[0].Translation))], [.. draws.SelectMany(d => d.Mesh.UVs!)]);
    }

    // ---------------------------------------------------------------- cutting a road in two

    [Fact]
    public void Split_CutsARoadInTwo_TheSecondPartATwinWithTheSameSettings()
    {
        var scene = new Scene { Name = "Cut" };
        var road = Line(scene, "Main", r => { r.Width = 9; r.Lanes = 4; r.Surface = RoadSurface.Concrete; r.Wear = 0.7f; r.StopLines = false; r.Crown = 0.1f; },
            new Vector3(0, 2, 0), new Vector3(0, 2, -30), new Vector3(0, 2, -60), new Vector3(0, 2, -90));
        var length = road.Length;
        var other = road.Split(30)!;
        Assert.NotNull(other);
        Assert.Equal("Main 2", other.Entity!.Name);
        Assert.Equal((9f, 4, RoadSurface.Concrete, 0.7f, false, 0.1f), (other.Width, other.Lanes, other.Surface, other.Wear, other.StopLines, other.Crown));
        Assert.InRange(road.Length, 29.5f, 30.5f);
        Assert.InRange(other.Length, length - 31, length - 29);
        // They meet exactly where the cut was.
        var (end, start) = (road.EndOf(false)!.Value.Point, other.EndOf(true)!.Value.Point);
        Assert.True(Vector3.Distance(end, start) < 0.01f, $"{end} vs {start}");
        Assert.Equal(2, scene.All().Count(e => e.Get<Road>() is not null));
        Assert.Null(road.Split(0.5f));                                                       // not at the very ends
        Assert.Null(other.Split(other.Length));
    }

    [Fact]
    public void SplitPoints_AreThePathsOfTheTwoHalves_AndChangeNothing()
    {
        var scene = new Scene { Name = "Cut" };
        var road = Line(scene, "Main", null, new Vector3(0, 0, 0), new Vector3(0, 0, -20), new Vector3(0, 0, -40));
        var before = road.Entity!.Get<Spline>()!.Points.ToList();
        var (first, second) = road.SplitPoints(20)!.Value;
        Assert.Equal(before, road.Entity.Get<Spline>()!.Points);
        Assert.Equal(new Vector3(0, 0, -20), first[^1]);                                     // the cut is at the middle control point: used, not doubled
        Assert.Equal(new Vector3(0, 0, -20), second[0]);
        Assert.Equal(3, before.Count);
        Assert.Equal([2, 2], [first.Count, second.Count]);
        var (a, b) = road.SplitPoints(10)!.Value;                                            // between control points: one is added on the curve
        Assert.Equal([2, 3], [a.Count, b.Count]);
        Assert.InRange(a[^1].Z, -10.5f, -9.5f);
        Assert.Equal(a[^1], b[0]);
        Assert.Null(road.SplitPoints(0.2f));
        Assert.Null(new Road().SplitPoints(5));
    }

    [Fact]
    public void TheDirectionOfARoadsEnd_IsRight_EvenWithTwoControlPointsOnTopOfEachOther()
    {
        var scene = new Scene { Name = "Doubled" };
        // The curve through P, P, Q overshoots backwards for a moment at P: the road still runs towards Q.
        var road = Line(scene, "R", null, new Vector3(0, 0, 0), new Vector3(0, 0, 0), new Vector3(80, 0, 0));
        Assert.True(Vector3.Distance(road.EndOf(true)!.Value.Direction, Vector3.UnitX) < 0.05f, $"{road.EndOf(true)!.Value.Direction}");
        Assert.True(Vector3.Distance(road.EndOf(false)!.Value.Direction, -Vector3.UnitX) < 0.05f);
        var other = Line(scene, "S", null, new Vector3(0, 0, 0), new Vector3(0, 0, -40), new Vector3(0, 0, -40), new Vector3(0, 0, -40));
        Assert.True(Vector3.Distance(other.EndOf(false)!.Value.Direction, Vector3.UnitZ) < 0.05f, $"{other.EndOf(false)!.Value.Direction}");
    }

    // ---------------------------------------------------------------- finding the arms

    [Fact]
    public void ARoadEnd_NearTheJunction_IsAnArm_OneFarAwayIsNot_AndThreeAreNeeded()
    {
        var scene = new Scene { Name = "Arms" };
        Line(scene, "A", null, new Vector3(-40, 0, 0), new Vector3(-20, 0, 0), new Vector3(0, 0, 0));
        Line(scene, "B", null, new Vector3(0, 0, 0), new Vector3(20, 0, 0), new Vector3(40, 0, 0));
        Line(scene, "Far", null, new Vector3(100, 0, 0), new Vector3(120, 0, 0), new Vector3(140, 0, 0));
        var junction = new RoadJunction { Reach = 8 };
        Add(scene, "J", Vector3.Zero, junction);
        Assert.Equal(2, junction.Arms.Count);
        Assert.False(junction.IsBuilt);                                                      // two roads meeting end to end need no junction
        Assert.Equal(0, junction.Triangles);
        Line(scene, "C", null, new Vector3(0, 0, 40), new Vector3(0, 0, 20), new Vector3(5, 0, 5));   // ends 7 m from the middle: within reach
        Thread.Sleep(130);
        Assert.Equal(3, junction.Arms.Count);
        Assert.True(junction.IsBuilt);
        Assert.Equal(["A", "B", "C"], junction.Arms.Select(a => a.Road.Entity!.Name).Order());
        junction.Reach = 3;                                                                  // C's end is now out of reach
        Thread.Sleep(130);
        Assert.Equal(2, junction.Arms.Count);
    }

    [Fact]
    public void TheArms_AreInOrderRoundTheJunction_WithTheDirectionIntoTheirRoad()
    {
        var (_, west, east, south, junction) = TJunction();
        var arms = junction.Arms;
        Assert.Equal(3, arms.Count);
        // Sorted by the angle of the way each leaves: east (+X), south (+Z), west (-X).
        Assert.Equal([east, south, west], arms.Select(a => a.Road));
        Assert.True(Vector3.Distance(arms[0].Direction, Vector3.UnitX) < 0.02f);
        Assert.True(Vector3.Distance(arms[1].Direction, Vector3.UnitZ) < 0.02f);
        Assert.True(Vector3.Distance(arms[2].Direction, -Vector3.UnitX) < 0.02f);
        Assert.Equal([true, false, false], arms.Select(a => a.AtStart));
        Assert.All(arms, a => Assert.Equal(3.5f, a.HalfWidth));
        Assert.True(Vector3.Distance(arms[0].Right, Vector3.UnitZ) < 0.02f);                // right of an arm that leaves eastwards is south
    }

    // ---------------------------------------------------------------- the layout

    [Fact]
    public void TheRoads_StopWhereTheJunctionBegins_PastTheirCornerKerbs()
    {
        var (_, west, east, south, junction) = TJunction();
        // At right angles: a road's edge meets the other's at its half width (3.5), and a kerb of radius 6 starts 6 m further out.
        Assert.All(new[] { west, east }, r => Assert.InRange(r.Length, 59, 61));
        Assert.InRange(south.Length, 49, 51);
        var (westMesh, _) = (Pieces(west), 0);
        Assert.InRange(westMesh.Uvs.Max(u => u.Y), 60 - 9.8f, 60 - 9.2f);                    // the west road's mesh stops 9.5 m from its end
        Assert.InRange(Pieces(east).Uvs.Min(u => u.Y), 9.2f, 9.8f);                          // the east road's starts 9.5 m after its start
        Assert.InRange(Pieces(south).Uvs.Max(u => u.Y), 50 - 9.8f, 50 - 9.2f);
        Assert.Equal(60, west.Length, 0);                                                    // but the road itself is still all there for scripts
        Assert.NotNull(west.Locate(new Vector3(-2, 0, 0)));
        Assert.True(junction.IsBuilt);
    }

    [Fact]
    public void WithoutTheJunction_TheRoadsRunToTheirEnds_AgainAMomentLater()
    {
        var (_, west, _, _, junction) = TJunction();
        Assert.InRange(Pieces(west).Uvs.Max(u => u.Y), 50, 51);
        junction.Enabled = false;
        Thread.Sleep(130);
        Assert.InRange(Pieces(west).Uvs.Max(u => u.Y), 59.9f, 60.1f);
        junction.Enabled = true;
        Thread.Sleep(130);
        Assert.InRange(Pieces(west).Uvs.Max(u => u.Y), 50, 51);
    }

    [Fact]
    public void TheOutline_GoesRoundTheJunction_AcrossEachMouth_AndRoundEachRoundedCorner()
    {
        var (_, _, _, _, junction) = TJunction();
        var outline = junction.Outline;
        Assert.Equal(3 * 2 + 2 * 7, outline.Count);                                          // 2 per mouth, and 7 more on each of the two rounded corners (an arc starts and ends on the mouths' points; the far edge of the through road is straight)
        Assert.True(junction.Contains(new Vector3(0, 0, 0)));
        Assert.True(junction.Contains(new Vector3(0, 0, 2)));
        Assert.False(junction.Contains(new Vector3(0, 0, -6)));                              // the far side of the through road
        Assert.False(junction.Contains(new Vector3(20, 0, 0)));
        // The mouth of the side road is 3.5 m each side of its middle, 9.5 m out.
        var mouth = outline.Where(p => MathF.Abs(p.Z - 9.5f) < 0.2f && MathF.Abs(MathF.Abs(p.X) - 3.5f) < 0.2f).ToList();
        Assert.Equal(2, mouth.Count);
        Assert.Same(junction, RoadJunction.At(junction.Entity!.Scene!, new Vector3(0, 0, 1)));
        Assert.Null(RoadJunction.At(junction.Entity.Scene!, new Vector3(40, 0, 0)));
    }

    [Fact]
    public void TheKerbCorners_AreRoundedArcsOfTheRadius_NotSharpCorners()
    {
        var (_, _, _, _, junction) = TJunction();
        junction.Radius = 6;
        Thread.Sleep(130);
        // The corner between the side road and the east road: the kerb is an arc round a point 6 m from both edges (at (3.5 + 6, 3.5 + 6) = (9.5, 9.5)).
        var corner = junction.Outline.Where(p => p.X > 3.4f && p.Z > 3.4f && p.X < 9.6f && p.Z < 9.6f).ToList();
        Assert.True(corner.Count >= 8, $"{corner.Count} points");
        Assert.All(corner, p => Assert.InRange(Vector2.Distance(new Vector2(p.X, p.Z), new Vector2(9.5f, 9.5f)), 5.9f, 6.1f));
        junction.Radius = 2;
        Thread.Sleep(130);
        Assert.InRange(junction.Arms.Count, 3, 3);
        var tighter = junction.Outline.Where(p => p.X > 3.4f && p.Z > 3.4f && p.X < 6f && p.Z < 6f).ToList();
        Assert.True(tighter.Count >= 8, $"{tighter.Count} points");
    }

    [Fact]
    public void TheSurface_IsABuiltMesh_AllFacingUp_OnTheGround_WithTheShoulderRoundTheKerbs()
    {
        var scene = new Scene { Name = "T" };
        var terrain = new Terrain { Resolution = 129, Size = new Vector3(200, 30, 200) };
        terrain.Flatten(5);
        Add(scene, "Land", Vector3.Zero, terrain);
        var through = Line(scene, "Through", null, new Vector3(-60, 5, 0), new Vector3(0, 5, 0), new Vector3(60, 5, 0));
        through.Split(60);
        Line(scene, "Side", null, new Vector3(0, 5, 50), new Vector3(0, 5, 25), new Vector3(0, 5, 0));
        var junction = new RoadJunction();
        Add(scene, "Junction", new Vector3(0, 5, 0), junction);
        var draw = junction.InstanceLayers().Single().Field.Visible(new Frustum(Matrix4x4.CreateOrthographic(100_000, 100_000, -100_000, 100_000)), Vector3.Zero, 0).ToArray().Single();
        var mesh = draw.Mesh;
        Assert.Equal("Road junction", mesh.Name);
        Assert.True(mesh.TriangleCount > 100);
        var offset = draw.Worlds[0].Translation;
        Assert.All(mesh.Positions, p => Assert.True(float.IsFinite(p.X + p.Y + p.Z)));
        Assert.All(mesh.Normals, n => Assert.True(n.Y > 0.5f, $"{n}"));
        var middle = mesh.Positions.Select(p => p + offset).Where(p => MathF.Abs(p.X) < 3 && MathF.Abs(p.Z) < 4).ToList();
        Assert.NotEmpty(middle);
        Assert.All(middle, p => Assert.Equal(5.05f, p.Y, 2));                                // the ground plus the road's lift
        Assert.Contains(mesh.Positions.Select(p => p + offset), p => MathF.Abs(p.Y - (5.05f - 0.1f)) < 0.01f);   // a fringe that tucks under the ground
        // Every triangle faces up.
        for (var t = 0; t < mesh.Indices.Count; t += 3)
        {
            var (a, b, c) = (mesh.Positions[(int)mesh.Indices[t]], mesh.Positions[(int)mesh.Indices[t + 1]], mesh.Positions[(int)mesh.Indices[t + 2]]);
            Assert.True(Vector3.Cross(b - a, c - a).Y >= -1e-4f, $"triangle {t / 3} faces down");
        }
        // Its UVs mark the asphalt as inside, and the shoulder and fringe beyond the road's edge (the shader reads them).
        Assert.Contains(mesh.UVs!, u => u.X == 0);
        Assert.Contains(mesh.UVs!, u => MathF.Abs(u.X - (3.5f + 1)) < 0.01f);
        Assert.Contains(mesh.UVs!, u => MathF.Abs(u.X - (3.5f + 1 + 0.6f)) < 0.01f);
    }

    [Fact]
    public void TheOutline_HasNoDoubledPoints_AtAnyHeight()
    {
        // The roads' ends are at 12 m up: the kerb arcs (which have no height of their own) must still be merged with the mouths' corners.
        var (_, _, _, _, junction) = TJunction(y: 12);
        Assert.Equal(20, junction.Outline.Count);
        for (var i = 0; i < junction.Outline.Count; i++)
        {
            var (a, b) = (junction.Outline[i], junction.Outline[(i + 1) % junction.Outline.Count]);
            Assert.True(new Vector2(a.X - b.X, a.Z - b.Z).Length() > 0.5f, $"points {i} and {i + 1} are the same place");
        }
    }

    [Fact]
    public void AFourWayJunction_FillsTheMiddle_WithFourRoundedCorners()
    {
        var scene = new Scene { Name = "Cross" };
        var ew = Line(scene, "EW", null, new Vector3(-60, 0, 0), new Vector3(0, 0, 0), new Vector3(60, 0, 0));
        var ns = Line(scene, "NS", null, new Vector3(0, 0, -60), new Vector3(0, 0, 0), new Vector3(0, 0, 60));
        ew.Split(60); ns.Split(60);
        var junction = new RoadJunction();
        Add(scene, "J", Vector3.Zero, junction);
        Assert.Equal(4, junction.Arms.Count);
        Assert.Equal(4 * 2 + 4 * 7, junction.Outline.Count);
        Assert.All(junction.Arms.Select(a => a.Road), r => Assert.InRange(Pieces(r).Uvs.Select(u => u.Y).Min() + (60 - Pieces(r).Uvs.Select(u => u.Y).Max()), 9.2f, 9.8f));
        foreach (var p in new[] { new Vector3(0, 0, 0), new Vector3(4, 0, 4), new Vector3(-4, 0, 4), new Vector3(4, 0, -4), new Vector3(-4, 0, -4) }) Assert.True(junction.Contains(p), $"{p}");
        Assert.False(junction.Contains(new Vector3(9, 0, 9)));                               // out in the rounded-off corner
    }

    [Fact]
    public void AnAngledJunction_FindsItsCornersWhereTheEdgesMeet()
    {
        var scene = new Scene { Name = "Fork" };
        Line(scene, "Stem", null, new Vector3(-50, 0, 0), new Vector3(-25, 0, 0), new Vector3(0, 0, 0));
        Line(scene, "Up", null, new Vector3(0, 0, 0), new Vector3(25, 0, -25), new Vector3(50, 0, -50));      // 45 degrees to one side
        Line(scene, "Down", null, new Vector3(0, 0, 0), new Vector3(25, 0, 25), new Vector3(50, 0, 50));      // and to the other
        var junction = new RoadJunction { Radius = 5 };
        Add(scene, "J", Vector3.Zero, junction);
        Assert.Equal(3, junction.Arms.Count);
        Assert.True(junction.IsBuilt);
        Assert.True(junction.Contains(Vector3.Zero));
        // Each of the two 135-degree corners is round: 9 points on the arc; the 90-degree one between the two branches too.
        Assert.True(junction.Outline.Count >= 3 * 2 + 9, $"{junction.Outline.Count} points");
        Assert.All(junction.Outline, p => Assert.True(float.IsFinite(p.X + p.Z)));
        foreach (var arm in junction.Arms) Assert.InRange(Pieces(arm.Road).Uvs.Select(u => u.Y).Where(y => y > 0).DefaultIfEmpty(0).Min(), 0, 60);
    }

    // ---------------------------------------------------------------- markings and settings

    [Fact]
    public void TheRoadsPaintAStopLine_ByTheJunction_AndTheJunctionHasNoLaneLines()
    {
        var (_, west, east, south, junction) = TJunction();
        var w = west.InstanceLayers().Single().Settings.Properties;
        Assert.Equal(-1f, w["StopStart"][0]);                                                // the west road's start is out in the country
        Assert.InRange(w["StopEnd"][0], 60 - 9.5f - 1.1f, 60 - 9.5f - 0.7f);                  // its end is 9.5 m from the junction, plus a little back
        var e = east.InstanceLayers().Single().Settings.Properties;
        Assert.InRange(e["StopStart"][0], 9.5f + 0.7f, 9.5f + 1.1f);
        Assert.Equal(-1f, e["StopEnd"][0]);
        Assert.InRange(south.InstanceLayers().Single().Settings.Properties["StopEnd"][0], 50 - 9.5f - 1.1f, 50 - 9.5f - 0.7f);

        south.StopLines = false;
        Assert.Equal(-1f, south.InstanceLayers().Single().Settings.Properties["StopEnd"][0]);

        var layer = junction.InstanceLayers().Single();
        Assert.Equal("Road", layer.Settings.Shader);
        Assert.False(layer.CastShadows);
        Assert.Equal((1f, 0f, -1f, -1f), (layer.Settings.Properties["Junction"][0], layer.Settings.Properties["Markings"][0], layer.Settings.Properties["StopStart"][0], layer.Settings.Properties["StopEnd"][0]));
        Assert.Equal(7f, layer.Settings.Properties["Width"][0]);
    }

    [Fact]
    public void TheJunction_TakesItsSurfaceFromTheRoads()
    {
        var (_, _, _, _, junction) = TJunction(r => { r.Surface = RoadSurface.Cobble; r.Wear = 0.9f; r.Tint = new Vector4(0.9f, 0.9f, 1, 1); });
        var p = junction.InstanceLayers().Single().Settings.Properties;
        Assert.Equal(((float)RoadSurface.Cobble, 0.9f), (p["Surface"][0], p["Wear"][0]));
        Assert.Equal([0.9f, 0.9f, 1f, 1f], p["Tint"]);
    }

    [Fact]
    public void TheRoadShader_KnowsJunctionsAndStopLines()
    {
        var shader = Shaders.Find("Road")!;
        Assert.Null(shader.Error);
        Assert.All(new[] { "Junction", "StopStart", "StopEnd" }, n => Assert.NotNull(shader.Find(n)));
        Assert.Contains("junction ? WorldPosition.xz", shader.Surface);
        Assert.Contains("StopStart", shader.Surface);
        Assert.Contains("StopEnd", shader.Surface);
    }

    [Fact]
    public void OnlyTheSettingsAreSaved_NotTheLayout()
    {
        var scene = new Scene { Name = "Saved" };
        var junction = new RoadJunction { Reach = 11, Radius = 9, GradeMargin = 20, BankSlope = 0.9f, PaintLayer = 3 };
        Add(scene, "J", new Vector3(4, 0, 4), junction);
        Line(scene, "R", r => r.StopLines = false, new Vector3(0, 0, 0), new Vector3(0, 0, -10), new Vector3(0, 0, -20));
        var json = SceneFile.Serialize(scene);
        Assert.True(json.Length < 6000, $"{json.Length} characters");
        var loaded = SceneFile.Deserialize(json);
        var j = loaded.All().Select(e => e.Get<RoadJunction>()).OfType<RoadJunction>().Single();
        Assert.Equal((11f, 9f, 20f, 0.9f, 3), (j.Reach, j.Radius, j.GradeMargin, j.BankSlope, j.PaintLayer));
        Assert.False(loaded.All().Select(e => e.Get<Road>()).OfType<Road>().Single().StopLines);
    }

    // ---------------------------------------------------------------- tidying up

    [Fact]
    public void SnapRoads_PullsTheEndsOntoTheJunction_KeepingTheirHeight()
    {
        var scene = new Scene { Name = "Snap" };
        Line(scene, "A", null, new Vector3(-40, 1, 3), new Vector3(-20, 2, 2), new Vector3(-2, 3, 2));
        Line(scene, "B", null, new Vector3(2, 4, -3), new Vector3(20, 5, -2), new Vector3(40, 6, -3));
        Line(scene, "C", null, new Vector3(1, 7, 40), new Vector3(1, 8, 20), new Vector3(1, 9, 4));
        var junction = new RoadJunction();
        Add(scene, "J", new Vector3(0, 0, 0), junction);
        Assert.Equal(3, junction.Arms.Count);
        Assert.Equal(3, junction.SnapRoads());
        foreach (var arm in junction.Arms)
        {
            var spline = arm.Road.Entity!.Get<Spline>()!;
            var end = spline.WorldPoint(arm.AtStart ? 0 : spline.Points.Count - 1);
            Assert.Equal((0f, 0f), (MathF.Round(end.X, 3), MathF.Round(end.Z, 3)));
        }
        Assert.Equal([3f, 4f, 9f], junction.Arms.Select(a => MathF.Round(a.Road.Entity!.Get<Spline>()!.WorldPoint(a.AtStart ? 0 : a.Road.Entity!.Get<Spline>()!.Points.Count - 1).Y)).Order());
        Assert.Equal(0, junction.SnapRoads());
    }

    [Fact]
    public void Grade_LevelsTheGroundUnderTheJunction_AndSlopesBanksAway()
    {
        var scene = new Scene { Name = "Graded" };
        var terrain = new Terrain { Resolution = 129, Size = new Vector3(64, 30, 64) };
        terrain.Flatten(5);
        Add(scene, "Land", Vector3.Zero, terrain);
        var through = Line(scene, "Through", r => r.Height = RoadHeight.Spline, new Vector3(-30, 8, 0), new Vector3(0, 8, 0), new Vector3(30, 8, 0));
        through.Split(30);
        Line(scene, "Side", r => r.Height = RoadHeight.Spline, new Vector3(0, 8, 30), new Vector3(0, 8, 15), new Vector3(0, 8, 0));
        var junction = new RoadJunction { GradeMargin = 14, BankSlope = 0.6f, PaintLayer = 2 };
        Add(scene, "J", Vector3.Zero, junction);
        var changed = junction.Grade(terrain);
        Assert.True(changed > 100, $"{changed} points");
        Assert.Equal(8, junction.SurfaceY, 2);
        Assert.Equal(8, terrain.HeightAt(new Vector3(0, 0, 0)), 2);                          // level at the junction's height
        Assert.Equal(8, terrain.HeightAt(new Vector3(2, 0, 3)), 2);
        Assert.InRange(terrain.HeightAt(new Vector3(0, 0, -6)), 7.0f, 7.2f);               // the far side: 2.5 m from the edge, 1.5 past the shoulder: 8 - 1.5 * 0.6
        Assert.Equal(5, terrain.HeightAt(new Vector3(0, 0, -25)), 2);                        // and meets the natural ground
        Assert.True(terrain.LayerWeightsAt(new Vector3(0, 0, 0)).Z > 0.5f);                  // the layer is painted under it
        Assert.Equal(0, new RoadJunction().Grade(terrain));                                  // nothing to grade for a junction in no scene
    }

    // ---------------------------------------------------------------- drawing

    static Matrix4x4 Camera(Vector3 eye, Vector3 target) => Matrix4x4.CreateLookAt(eye, target, Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1.2f, 1.5f, 0.1f, 1500);

    [Fact]
    public void TheSceneRenderer_DrawsTheJunctionSurface_WhenInView_WithNoShadow()
    {
        var (scene, _, _, _, junction) = TJunction();
        Add(scene, "Sun", Vector3.Zero, new Light { Shadows = ShadowMode.Hard }).Transform.Rotation = new Vector3(-50, 30, 0);
        var context = new RecordingContext();
        SceneRenderer.Render(context, scene, new SceneView(Camera(new Vector3(0, 20, 25), Vector3.Zero), new Vector4(0, 0, 0, 1)));
        Assert.Contains(context.Instanced, d => d.Mesh.Name == "Road junction");
        Assert.DoesNotContain(context.ShadowCasters, c => c.Instances is not null);
        Assert.True(junction.WasDrawn);

        context = new RecordingContext();
        SceneRenderer.Render(context, scene, new SceneView(Camera(new Vector3(0, 20, 400), new Vector3(0, 20, 800)), new Vector4(0, 0, 0, 1)));
        Assert.DoesNotContain(context.Instanced, d => d.Mesh.Name == "Road junction");
    }

    // ---------------------------------------------------------------- the network

    [Fact]
    public void TheNetwork_HasANodeWhereRoadsMeet_AndOneAtEachLooseEnd()
    {
        var (scene, west, east, south, junction) = TJunction();
        var graph = RoadNetwork.Of(scene);
        Assert.Equal(3, graph.Edges.Count);
        Assert.Equal(4, graph.Nodes.Count);                                                  // the junction, and the far end of each road
        var node = graph.NodeOf(west, false)!;
        Assert.Same(node, graph.NodeOf(east, true));
        Assert.Same(node, graph.NodeOf(south, false));
        Assert.Same(junction, node.Junction);
        Assert.Equal(3, node.Edges.Count);
        Assert.Null(graph.NodeOf(west, true)!.Junction);
        Assert.Single(graph.NodeOf(west, true)!.Edges);
        Assert.True(Vector3.Distance(node.Position with { Y = 0 }, Vector3.Zero) < 0.5f);
        Assert.Same(node, graph.Nearest(new Vector3(3, 0, 2)));
        Assert.Equal(west.Length, node.Edges.First(e => e.Road == west).Length);
    }

    [Fact]
    public void RoadEndsThatMeetWithoutAJunction_AreOneNode()
    {
        var scene = new Scene { Name = "Chain" };
        var a = Line(scene, "A", null, new Vector3(0, 0, 0), new Vector3(0, 0, -20), new Vector3(0, 0, -40));
        var b = Line(scene, "B", null, new Vector3(1, 0, -42), new Vector3(10, 0, -60), new Vector3(30, 0, -80));
        var far = Line(scene, "Far", null, new Vector3(200, 0, 0), new Vector3(220, 0, 0), new Vector3(240, 0, 0));
        var graph = RoadNetwork.Of(scene);
        Assert.Same(graph.NodeOf(a, false), graph.NodeOf(b, true));
        Assert.NotSame(graph.NodeOf(a, false), graph.NodeOf(far, true));
        Assert.Equal(5, graph.Nodes.Count);
    }

    [Fact]
    public void ARoute_AcrossAJunction_FollowsTheCentreLines_AndKnowsItsLengthAndRoads()
    {
        var (scene, west, east, south, _) = TJunction();
        var graph = RoadNetwork.Of(scene);
        var route = graph.Route(new Vector3(-50, 0, 0), new Vector3(0, 0, 45), step: 5)!;
        Assert.NotNull(route);
        Assert.Equal([west, south], route.Roads);
        Assert.InRange(route.Length, 94, 96);                                                // 50 along the west road, 45 up the side road
        Assert.True(Vector3.Distance(route.Waypoints[0], new Vector3(-50, 0, 0)) < 1);
        Assert.True(Vector3.Distance(route.Waypoints[^1], new Vector3(0, 0, 45)) < 1);
        Assert.Contains(route.Waypoints, p => Vector3.Distance(p, Vector3.Zero) < 4f);     // goes through the junction (a turn cuts the corner, so not through the very middle)
        for (var i = 1; i < route.Waypoints.Count; i++) Assert.True(Vector3.Distance(route.Waypoints[i], route.Waypoints[i - 1]) <= 5.5f, $"gap at {i}");

        var across = graph.Route(new Vector3(-30, 0, 0), new Vector3(50, 0, 0))!;           // straight through, west to east
        Assert.Equal([west, east], across.Roads);
        Assert.InRange(across.Length, 79, 81);
        var same = graph.Route(new Vector3(-50, 0, 0), new Vector3(-10, 0, 0))!;            // on one road
        Assert.Equal([west], same.Roads);
        Assert.InRange(same.Length, 39, 41);
        Assert.InRange(same.Waypoints[^1].X, -11, -9);
        var back = graph.Route(new Vector3(-10, 0, 0), new Vector3(-50, 0, 0))!;           // and the other way
        Assert.True(back.Waypoints[0].X > back.Waypoints[^1].X);
    }

    [Fact]
    public void ARoute_KeepsToTheRight_AndIsNullWhenThereIsNoWay()
    {
        var (scene, _, _, _, _) = TJunction();
        var island = Line(scene, "Island", null, new Vector3(-40, 0, 100), new Vector3(0, 0, 100), new Vector3(40, 0, 100));
        var graph = RoadNetwork.Of(scene);
        var east = graph.Route(new Vector3(-50, 0, 0), new Vector3(50, 0, 0), step: 10, laneOffset: 2)!;
        Assert.All(east.Waypoints, p => Assert.InRange(p.Z, 1.9f, 2.1f));                    // travelling east, the right is +Z
        var west = graph.Route(new Vector3(50, 0, 0), new Vector3(-50, 0, 0), step: 10, laneOffset: 2)!;
        Assert.All(west.Waypoints, p => Assert.InRange(p.Z, -2.1f, -1.9f));                  // travelling west, it is -Z
        Assert.Null(graph.Route(new Vector3(-50, 0, 0), new Vector3(0, 0, 100)));             // the island is not connected
        Assert.Null(graph.Route(new Vector3(-50, 0, 0), new Vector3(300, 0, 300)));           // nowhere near a road
        Assert.NotNull(island);
    }

    // ---------------------------------------------------------------- the editor

    [Fact]
    public void TheJunctionInspector_ListsTheArms_AndSnapRoadsIsOneUndoStep()
    {
        var editor = new EditorContext();
        new Host.Extensions.ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
        var scene = editor.Scenes.Active;
        var junctionEntity = SceneCommands.CreateJunction(editor);
        var junction = junctionEntity.Get<RoadJunction>()!;
        var origin = junctionEntity.Transform.WorldPosition();
        editor.Selection.Select([junctionEntity]);
        var gui = new FakeGui { SectionsOpen = true };
        (editor.Panels.OpenPanels.FirstOrDefault(p => p.Descriptor.Id == "geewiz.inspector") ?? editor.Panels.Open("geewiz.inspector")).OnGui(gui);
        Assert.Contains(gui.Drawn, d => d.Contains("needs three or more roads"));

        void Make(string name, Vector3 a, Vector3 b, Vector3 c) => editor.Scenes.CreateEntity(name, setup: e => { e.Add(new Spline { Points = [a, b, c] }); e.Add(new Road()); });
        Make("A", origin + new Vector3(-40, 0, 3), origin + new Vector3(-20, 0, 2), origin + new Vector3(-3, 0, 1));
        Make("B", origin + new Vector3(3, 0, -1), origin + new Vector3(20, 0, -2), origin + new Vector3(40, 0, -3));
        Make("C", origin + new Vector3(1, 0, 40), origin + new Vector3(1, 0, 20), origin + new Vector3(2, 0, 4));
        Thread.Sleep(130);
        editor.Selection.Select([junctionEntity]);                                            // (making an entity selects it)
        gui = new FakeGui { SectionsOpen = true };
        editor.Panels.OpenPanels.First(p => p.Descriptor.Id == "geewiz.inspector").OnGui(gui);
        Assert.Contains(gui.Drawn, d => d.Contains("3 roads meet here"));
        Assert.Contains(gui.Drawn, d => d.Contains("A (end"));
        var ids = gui.ItemIds.Select(i => i.Split('/').Last()).ToList();
        Assert.Contains("Snap Roads##junction", ids);
        Assert.Contains("Grade Terrain##junction", ids);

        var ends = junction.Arms.Select(a => a.Point).ToList();
        gui = new FakeGui { SectionsOpen = true, Click = { "Snap Roads" } };
        editor.Panels.OpenPanels.First(p => p.Descriptor.Id == "geewiz.inspector").OnGui(gui);
        Assert.All(junction.Arms, a => Assert.True(new Vector2(a.Point.X - origin.X, a.Point.Z - origin.Z).Length() < 0.01f));
        editor.Undo.Undo();
        Assert.Equal(ends.Select(p => (MathF.Round(p.X, 2), MathF.Round(p.Z, 2))), junction.Arms.Select(a => (MathF.Round(a.Point.X, 2), MathF.Round(a.Point.Z, 2))));
        Assert.NotNull(scene);
    }

    [Fact]
    public void TheRoadInspector_CutsARoadInTwo_AsOneUndoStep_AndOffersStopLines()
    {
        var editor = new EditorContext();
        new Host.Extensions.ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
        var entity = SceneCommands.CreateRoad(editor);
        var road = entity.Get<Road>()!;
        var spline = entity.Get<Spline>()!;
        var points = spline.Points.ToList();
        var before = editor.Scenes.Active.All().Count();
        editor.Selection.Select([entity]);
        var gui = new FakeGui { SectionsOpen = true };
        (editor.Panels.OpenPanels.FirstOrDefault(p => p.Descriptor.Id == "geewiz.inspector") ?? editor.Panels.Open("geewiz.inspector")).OnGui(gui);
        var ids = gui.ItemIds.Select(i => i.Split('/').Last()).ToList();
        Assert.Contains("Stop Lines", ids);
        Assert.Contains("Split Road##road", ids);

        gui = new FakeGui { SectionsOpen = true, Click = { "Split Road" } };
        editor.Panels.OpenPanels.First(p => p.Descriptor.Id == "geewiz.inspector").OnGui(gui);
        Assert.Equal(before + 1, editor.Scenes.Active.All().Count());
        Assert.Equal(2, editor.Scenes.Active.All().Count(e => e.Get<Road>() is not null));
        Assert.True(spline.Points.Count < points.Count + 1);
        editor.Undo.Undo();
        Assert.Equal(before, editor.Scenes.Active.All().Count());
        Assert.Equal(points, spline.Points);
        editor.Undo.Redo();
        Assert.Equal(before + 1, editor.Scenes.Active.All().Count());
        Assert.NotNull(road);
    }
}
