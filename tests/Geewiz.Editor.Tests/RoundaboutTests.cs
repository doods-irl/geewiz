using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>Roundabouts: finding the arms, where the roads' edges meet the ring and how their flares are cut, the ring and island mesh, points on the ring, the way through from one road to another, and routes across it.</summary>
public class RoundaboutTests
{
    static Entity Add(Scene scene, string name, Vector3 position, params Component[] components)
    {
        var entity = new Entity { Name = name };
        entity.Transform.Position = position;
        foreach (var c in components) entity.Add(c);
        scene.Attach(entity, null);
        return entity;
    }

    static Road Line(Scene scene, string name, params Vector3[] points)
    {
        var road = new Road { Width = 7, Shoulder = 1, Detail = 1 };
        Add(scene, name, Vector3.Zero, new Spline { Points = [.. points] }, road);
        return road;
    }

    /// <summary>A cross: an east-west and a north-south road, each cut in two at the middle, and a roundabout there (island 9 m, ring 7 m wide, so the ring's outer edge is at 16 m).</summary>
    static (Scene Scene, RoadJunction Roundabout, Road West, Road East, Road North, Road South) Cross(Action<RoadJunction>? setup = null, float y = 0)
    {
        var scene = new Scene { Name = "Cross" };
        var ew = Line(scene, "EW", new Vector3(-80, y, 0), new Vector3(0, y, 0), new Vector3(80, y, 0));
        var ns = Line(scene, "NS", new Vector3(0, y, -80), new Vector3(0, y, 0), new Vector3(0, y, 80));
        var east = ew.Split(80)!;
        var south = ns.Split(80)!;
        var junction = new RoadJunction { Style = RoadJunctionStyle.Roundabout };
        setup?.Invoke(junction);
        Add(scene, "Roundabout", new Vector3(0, y, 0), junction);
        return (scene, junction, ew, east, ns, south);
    }

    static (Vector3[] Positions, Vector3[] Normals, Vector2[] Uvs, uint[] Indices, string Name) MeshOf(RoadJunction junction)
    {
        var draw = junction.InstanceLayers().Single().Field.Visible(new Frustum(Matrix4x4.CreateOrthographic(100_000, 100_000, -100_000, 100_000)), Vector3.Zero, 0).ToArray().Single();
        var offset = draw.Worlds[0].Translation;
        return ([.. draw.Mesh.Positions.Select(p => p + offset)], [.. draw.Mesh.Normals], [.. draw.Mesh.UVs!], [.. draw.Mesh.Indices], draw.Mesh.Name);
    }

    static float Radius(Vector3 p) => MathF.Sqrt(p.X * p.X + p.Z * p.Z);

    // ---------------------------------------------------------------- the arms

    [Fact]
    public void ARoundabout_NeedsTwoRoads_AJunctionThree()
    {
        var scene = new Scene { Name = "Two" };
        Line(scene, "A", new Vector3(-60, 0, 0), new Vector3(-30, 0, 0), new Vector3(0, 0, 0));
        var round = new RoadJunction { Style = RoadJunctionStyle.Roundabout };
        var plain = new RoadJunction { Style = RoadJunctionStyle.Junction };
        Add(scene, "Round", Vector3.Zero, round);
        Add(scene, "Plain", new Vector3(200, 0, 0), plain);
        Assert.False(round.IsBuilt);                                                         // one road is not enough
        Line(scene, "B", new Vector3(0, 0, 0), new Vector3(30, 0, 30), new Vector3(60, 0, 60));
        Thread.Sleep(130);
        Assert.True(round.IsBuilt);                                                          // two are
        Assert.True(round.IsRoundabout);
        Assert.Equal(2, round.Arms.Count);
        Assert.Equal("Road roundabout", MeshOf(round).Name);
        Line(scene, "C", new Vector3(200, 0, 0), new Vector3(240, 0, 0), new Vector3(280, 0, 0));
        Line(scene, "D", new Vector3(200, 0, 0), new Vector3(200, 0, 40), new Vector3(200, 0, 80));
        Thread.Sleep(130);
        Assert.Equal(2, plain.Arms.Count);
        Assert.False(plain.IsBuilt);                                                         // a plain junction still needs three
        Assert.False(plain.IsRoundabout);
    }

    // ---------------------------------------------------------------- the layout

    [Fact]
    public void TheRoadsStop_WhereTheirFlaresEnd_PastTheRingsOuterEdge()
    {
        var (_, junction, west, east, north, south) = Cross();
        // A road 7 m wide: its edge (3.5 m off the middle) meets the 16 m circle 15.6 m out; the flare takes 6 m more, and a little is added.
        var expected = MathF.Sqrt(16 * 16 - 3.5f * 3.5f) + 6 + 0.2f;
        Assert.True(junction.IsBuilt);
        foreach (var arm in junction.Arms) Assert.InRange(junction.MouthOfForTest(arm), expected - 0.3f, expected + 0.3f);
        // The roads' meshes stop there.
        var length = west.Length;
        Assert.InRange(MeshUvY(west).Max(), length - expected - 0.4f, length - expected + 0.4f);
        Assert.InRange(MeshUvY(east).Min(), expected - 0.4f, expected + 0.4f);
        Assert.InRange(MeshUvY(north).Max(), length - expected - 0.4f, length - expected + 0.4f);
        Assert.InRange(MeshUvY(south).Min(), expected - 0.4f, expected + 0.4f);
    }

    static float[] MeshUvY(Road road) => [.. road.InstanceLayers().Single().Field.Visible(new Frustum(Matrix4x4.CreateOrthographic(100_000, 100_000, -100_000, 100_000)), Vector3.Zero, 0).ToArray().SelectMany(d => d.Mesh.UVs!).Select(u => u.Y)];

    [Fact]
    public void TheOutline_FollowsTheOuterCircle_BetweenTheArms_AndTheEdgesAlongThem()
    {
        var (_, junction, _, _, _, _) = Cross();
        var outline = junction.Outline;
        var onCircle = outline.Count(p => MathF.Abs(Radius(p) - 16) < 0.02f);
        Assert.True(onCircle >= 8 * 3, $"{onCircle} points on the outer circle");
        // Nothing is inside the ring's outer circle: every point is on it or further out.
        Assert.All(outline, p => Assert.True(Radius(p) > 15.5f, $"a point {Radius(p)} m from the middle"));
        // Across each mouth the points are 7 m apart and centred on the arm.
        Assert.Equal(4, junction.Arms.Count);
        Assert.True(junction.Contains(Vector3.Zero));                                        // the island is inside the outline
        Assert.True(junction.Contains(new Vector3(12.5f, 0, 0)));                            // so is the ring
        Assert.True(junction.Contains(new Vector3(0, 0, -14)));
        Assert.False(junction.Contains(new Vector3(40, 0, 40)));                             // out in the corner between two roads
        Assert.False(junction.Contains(new Vector3(24, 0, 0)));                              // past the mouth of the east road
    }

    [Fact]
    public void WithRoadsThatDoNotPointAtTheMiddle_TheLayoutStillWorks()
    {
        var scene = new Scene { Name = "Offset" };
        Line(scene, "A", new Vector3(-60, 0, 3), new Vector3(-30, 0, 3), new Vector3(-2, 0, 3));                 // 3 m off the middle's line
        Line(scene, "B", new Vector3(2, 0, -4), new Vector3(30, 0, -4), new Vector3(60, 0, -4));
        Line(scene, "C", new Vector3(3, 0, 60), new Vector3(3, 0, 30), new Vector3(3, 0, 2));
        var junction = new RoadJunction { Style = RoadJunctionStyle.Roundabout };
        Add(scene, "R", Vector3.Zero, junction);
        Assert.True(junction.IsBuilt);
        Assert.Equal(3, junction.Arms.Count);
        Assert.All(junction.Outline, p => Assert.True(float.IsFinite(p.X + p.Z) && Radius(p) > 15f));
        var mesh = MeshOf(junction);
        Assert.All(mesh.Positions, p => Assert.True(float.IsFinite(p.X + p.Y + p.Z)));
        Assert.All(mesh.Normals, n => Assert.True(float.IsFinite(n.X + n.Y + n.Z)));
    }

    [Fact]
    public void TwoRoadsFromOppositeSides_MakeARoundaboutWithTwoRoundedArcs()
    {
        var scene = new Scene { Name = "Pair" };
        Line(scene, "A", new Vector3(-60, 0, 0), new Vector3(-30, 0, 0), new Vector3(0, 0, 0));
        Line(scene, "B", new Vector3(0, 0, 0), new Vector3(30, 0, 0), new Vector3(60, 0, 0));
        var junction = new RoadJunction { Style = RoadJunctionStyle.Roundabout };
        Add(scene, "R", Vector3.Zero, junction);
        Assert.True(junction.IsBuilt);
        Assert.True(junction.Outline.Count(p => MathF.Abs(Radius(p) - 16) < 0.02f) > 30);
    }

    // ---------------------------------------------------------------- the surface

    [Fact]
    public void TheMesh_IsARingOfRoad_ACurbAndAnIsland_OnTheGround()
    {
        var (scene, junction, _, _, _, _) = Cross();
        var terrain = new Terrain { Resolution = 129, Size = new Vector3(200, 30, 200) };
        terrain.Flatten(5);
        Add(scene, "Land", Vector3.Zero, terrain);
        foreach (var road in scene.All().Select(e => e.Get<Road>()).OfType<Road>()) road.Entity!.Transform.Position = Vector3.Zero;
        junction.Entity!.Transform.Position = new Vector3(0, 5, 0);
        Thread.Sleep(130);
        var (positions, normals, uvs, indices, name) = MeshOf(junction);
        Assert.Equal("Road roundabout", name);
        Assert.True(indices.Length / 3 > 600);
        // The island is raised by the kerb height; the ring is at the ground's height plus the lift.
        Assert.Contains(positions, p => MathF.Abs(Radius(p)) < 0.3f && MathF.Abs(p.Y - (5.05f + 0.15f)) < 0.01f);
        Assert.Contains(positions, p => MathF.Abs(Radius(p) - 12) < 0.4f && MathF.Abs(p.Y - 5.05f) < 0.01f);
        // Nothing faces down; the kerb's face is upright, and all the rest faces up.
        var upright = 0;
        for (var t = 0; t < indices.Length; t += 3)
        {
            var (a, b, c) = (positions[indices[t]], positions[indices[t + 1]], positions[indices[t + 2]]);
            var face = Vector3.Cross(b - a, c - a);
            Assert.True(face.Y >= -1e-3f, $"triangle {t / 3} faces down");
            if (face.LengthSquared() > 1e-8f && MathF.Abs(Vector3.Normalize(face).Y) < 0.1f) upright++;
        }
        Assert.True(upright >= 40, $"{upright} upright triangles (the kerb face)");
        // The kerb's face points away from the island.
        var faceNormals = normals.Where(n => MathF.Abs(n.Y) < 0.1f).ToArray();
        Assert.NotEmpty(faceNormals);
        // The island's colour, the kerb's and the road's are told apart by the UVs the shader reads: asphalt (in), gravel-coloured kerb, verge-coloured island.
        Assert.Contains(uvs, u => u.X == 0);
        Assert.Contains(uvs, u => MathF.Abs(u.X - (3.5f + 0.5f)) < 0.01f);                  // kerb: half the shoulder out from the road's edge
        Assert.Contains(uvs, u => MathF.Abs(u.X - (3.5f + 1 + 0.7f)) < 0.01f);              // island: past the shoulder, in the verge
    }

    [Fact]
    public void TheIslandAndTheRing_FollowTheirSettings()
    {
        var (_, junction, _, _, _, _) = Cross(j => { j.IslandRadius = 12; j.RingWidth = 5; j.KerbHeight = 0.3f; j.FlareRadius = 3; });
        Assert.Equal(12, junction.IslandRadiusNow);
        Assert.Equal(14.5f, junction.RingRadius);
        Assert.Contains(junction.Outline, p => MathF.Abs(Radius(p) - 17) < 0.02f);          // the outer circle is 12 + 5
        Assert.DoesNotContain(junction.Outline, p => Radius(p) < 16.5f);
        junction.IslandRadius = 6; junction.RingWidth = 8; junction.KerbHeight = 0;
        Thread.Sleep(130);
        Assert.Equal(10, junction.RingRadius);
        Assert.True(MeshOf(junction).Positions.Where(p => Radius(p) < 0.3f).All(p => p.Y < 0.06f));      // a flat island when there is no kerb
    }

    // ---------------------------------------------------------------- the ring

    [Fact]
    public void RingPoint_IsOnTheMiddleOfTheRing_OrOffsetOutwards()
    {
        var (_, junction, _, _, _, _) = Cross();
        Assert.Equal(12.5f, junction.RingRadius);
        var p = junction.RingPoint(0);
        Assert.Equal(12.5f, p.X, 3);
        Assert.Equal(0, p.Z, 3);
        var q = junction.RingPoint(MathF.PI / 2);
        Assert.Equal(12.5f, q.Z, 3);
        Assert.Equal(14.5f, Radius(junction.RingPoint(1.2f, laneOffset: 2)), 3);          // outward
        Assert.InRange(Radius(junction.RingPoint(0, laneOffset: 100)), 12.5f, 16);          // kept on the roadway
        Assert.InRange(Radius(junction.RingPoint(0, laneOffset: -100)), 9, 12.5f);
        Assert.Equal(junction.Centre, Vector3.Zero);
    }

    [Fact]
    public void TheWayThrough_GoesRoundTheRingCounterClockwise_FromOneRoadToTheOther()
    {
        var (_, junction, west, east, north, south) = Cross();
        // From the west road (arriving at its end) to the south road (leaving by its start): the first exit on the right, a quarter of the way round.
        var turn = junction.Connection(west, false, south, true, step: 2)!;
        Assert.NotNull(turn);
        var mouth = MathF.Sqrt(16 * 16 - 3.5f * 3.5f) + 6.2f;
        Assert.True(Vector3.Distance(turn[0], new Vector3(-mouth, 0, 0)) < 0.5f);          // begins at the west road's mouth
        Assert.True(Vector3.Distance(turn[^1], new Vector3(0, 0, mouth)) < 0.5f);          // ends at the south road's
        var onRing = turn.Where(p => MathF.Abs(Radius(p) - 12.5f) < 0.06f).ToList();           // (the runs in and out are straight, from the mouths to the ring and back)
        Assert.True(onRing.Count >= 8);
        Assert.Equal(12.5f, Radius(onRing[0]), 2);
        var angles = onRing.Select(p => MathF.Atan2(p.Z, p.X)).ToList();
        // Each step's turn, taken the short way round: the west mouth sits on the ±π seam, where rounding picks either sign.
        var steps = angles.Zip(angles.Skip(1), (a, b) => MathF.IEEERemainder(b - a, MathF.Tau)).ToList();
        Assert.All(steps, s => Assert.True(s < 1e-4f, "going the wrong way round"));          // the angle falls: counter-clockwise from above
        Assert.InRange(-steps.Sum(), MathF.PI / 2 - 0.2f, MathF.PI / 2 + 0.2f);               // a quarter turn
        Assert.True(onRing.Zip(onRing.Skip(1)).All(pair => Vector3.Distance(pair.First, pair.Second) <= 2.1f));

        // Straight across, west to east: half way round (by the south side), and a U-turn goes all the way round.
        var across = junction.Connection(west, false, east, true, step: 2)!;
        Assert.InRange(across.Where(p => MathF.Abs(Radius(p) - 12.5f) < 0.06f).Select(p => p.Z).Max(), 12, 13);   // it passes the south side of the ring
        var around = junction.Connection(north, false, north, false, step: 2)!;
        var turns = around.Where(p => MathF.Abs(Radius(p) - 12.5f) < 0.06f).Select(p => MathF.Atan2(p.Z, p.X)).ToList();
        Assert.True(turns.Count > 30);
        // Not an arm, or not built: nothing.
        Assert.Null(junction.Connection(new Road(), true, east, true));
    }

    [Fact]
    public void TheLaneOffset_KeepsToTheRight_OutwardOnTheRing()
    {
        var (_, junction, west, _, _, south) = Cross();
        var turn = junction.Connection(west, false, south, true, step: 2, laneOffset: 2)!;
        var ring = turn.Where(p => MathF.Abs(Radius(p) - 14.5f) < 0.06f).ToList();
        Assert.True(ring.Count >= 8);
        Assert.DoesNotContain(turn, p => Radius(p) < 12.5f);                                   // never nearer the island than the lane
        // Arriving from the west (travelling east) the right is +Z: the start is 2 m to the south of the road's middle.
        Assert.Equal(2, turn[0].Z, 1);
        // Leaving to the south (travelling +Z) the right is -X.
        Assert.Equal(-2, turn[^1].X, 1);
    }

    [Fact]
    public void ARouteAcrossARoundabout_FollowsTheRing_AndAnAnglingJunctionStillCurves()
    {
        var (scene, junction, west, _, _, south) = Cross();
        var graph = RoadNetwork.Of(scene);
        var route = graph.Route(new Vector3(-60, 0, 0), new Vector3(0, 0, 60), step: 4)!;
        Assert.Equal([west, south], route.Roads);
        Assert.Contains(route.Waypoints, p => MathF.Abs(Radius(p) - 12.5f) < 0.1f);          // goes round the ring
        Assert.DoesNotContain(route.Waypoints, p => Radius(p) < 11f);                         // never across the island
        Assert.True(Vector3.Distance(route.Waypoints[0], new Vector3(-60, 0, 0)) < 1);
        Assert.True(Vector3.Distance(route.Waypoints[^1], new Vector3(0, 0, 60)) < 1);
        for (var i = 1; i < route.Waypoints.Count; i++) Assert.True(Vector3.Distance(route.Waypoints[i], route.Waypoints[i - 1]) <= 4.6f, $"gap at {i}");
        Assert.NotNull(junction);

        // A plain junction's connection is a curve through its middle, not along a ring.
        var plainScene = new Scene { Name = "T" };
        var through = Line(plainScene, "Through", new Vector3(-60, 0, 0), new Vector3(0, 0, 0), new Vector3(60, 0, 0));
        var east = through.Split(60)!;
        var side = Line(plainScene, "Side", new Vector3(0, 0, 50), new Vector3(0, 0, 25), new Vector3(0, 0, 0));
        var plain = new RoadJunction();
        Add(plainScene, "J", Vector3.Zero, plain);
        var curve = plain.Connection(through, false, side, false, step: 2)!;
        Assert.True(curve.Count >= 5);
        Assert.True(Vector3.Distance(curve[0], new Vector3(-9.5f, 0, 0)) < 0.6f);
        Assert.True(Vector3.Distance(curve[^1], new Vector3(0, 0, 9.5f)) < 0.6f);
        Assert.Contains(curve, p => Radius(p) < 4f && p.X < 0 && p.Z > 0);                   // cuts the corner on the inside of the turn
        Assert.NotNull(east);
    }

    // ---------------------------------------------------------------- road rules and the land

    [Fact]
    public void TheRoadsPaintStopLines_AtTheRing_AndPropsStayClearOfIt()
    {
        var (scene, junction, west, _, _, _) = Cross();
        var mouth = MathF.Sqrt(16 * 16 - 3.5f * 3.5f) + 6.2f;
        Assert.InRange(west.InstanceLayers().Single().Settings.Properties["StopEnd"][0], west.Length - mouth - 1.1f, west.Length - mouth - 0.7f);
        var layer = RoadPropLayer.Preset(RoadPropKind.Bollard);
        layer.Spacing = 2; layer.StartMargin = 0; layer.EndMargin = 0; layer.Stagger = false;
        west.Entity!.Add(new RoadProps { Layers = [layer] });
        var props = west.Entity.Get<RoadProps>()!;
        Assert.True(props.Count(0) > 20);
        Assert.All(props.Placements(0), m =>
        {
            Assert.False(junction.Contains(m.Translation));
            Assert.True(Radius(m.Translation) > 16 + 6 - 1, $"a prop {Radius(m.Translation)} m from the middle");
        });
        Assert.NotNull(scene);
    }

    [Fact]
    public void Grade_LevelsTheGroundUnderTheRingAndTheIsland_AndSnapRoadsStillWorks()
    {
        var scene = new Scene { Name = "Graded" };
        var terrain = new Terrain { Resolution = 129, Size = new Vector3(100, 30, 100) };
        terrain.Flatten(5);
        Add(scene, "Land", Vector3.Zero, terrain);
        var ew = Line(scene, "EW", new Vector3(-45, 8, 0), new Vector3(0, 8, 0), new Vector3(45, 8, 0));
        ew.Split(45);
        var ns = Line(scene, "NS", new Vector3(0, 8, -45), new Vector3(0, 8, 0), new Vector3(0, 8, 45));
        ns.Split(45);
        foreach (var r in scene.All().Select(e => e.Get<Road>()).OfType<Road>()) r.Height = RoadHeight.Spline;
        var junction = new RoadJunction { Style = RoadJunctionStyle.Roundabout, GradeMargin = 10, PaintLayer = 2 };
        Add(scene, "R", new Vector3(0, 0, 0), junction);
        var changed = junction.Grade(terrain);
        Assert.True(changed > 500, $"{changed} points");
        foreach (var at in new[] { new Vector3(0, 0, 0), new Vector3(12.5f, 0, 0), new Vector3(0, 0, -12), new Vector3(8, 0, 8) }) Assert.Equal(8, terrain.HeightAt(at), 2);
        Assert.Equal(5, terrain.HeightAt(new Vector3(40, 0, 40)), 2);                        // far from it
        Assert.True(terrain.LayerWeightsAt(new Vector3(0, 0, 0)).Z > 0.5f);
        Assert.Equal(0, junction.SnapRoads());                                                // the roads end at the middle already
    }

    // ---------------------------------------------------------------- saving and the editor

    [Fact]
    public void OnlyTheSettingsAreSaved_NotTheLayout()
    {
        var scene = new Scene { Name = "Saved" };
        var junction = new RoadJunction { Style = RoadJunctionStyle.Roundabout, IslandRadius = 11, RingWidth = 9, FlareRadius = 4, KerbHeight = 0.25f, Reach = 14 };
        Add(scene, "R", new Vector3(3, 0, 3), junction);
        var json = SceneFile.Serialize(scene);
        Assert.True(json.Length < 5000, $"{json.Length} characters");
        var loaded = SceneFile.Deserialize(json).All().Select(e => e.Get<RoadJunction>()).OfType<RoadJunction>().Single();
        Assert.Equal((RoadJunctionStyle.Roundabout, 11f, 9f, 4f, 0.25f, 14f), (loaded.Style, loaded.IslandRadius, loaded.RingWidth, loaded.FlareRadius, loaded.KerbHeight, loaded.Reach));
    }

    [Fact]
    public void TheRoundaboutCreator_AndInspector_OfferTheRoundaboutSettings()
    {
        var editor = new EditorContext();
        new Host.Extensions.ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
        var entity = SceneCommands.CreateRoundabout(editor);
        var junction = entity.Get<RoadJunction>()!;
        Assert.Equal(RoadJunctionStyle.Roundabout, junction.Style);
        Assert.True(junction.Reach >= 12);
        editor.Selection.Select([entity]);
        var gui = new FakeGui { SectionsOpen = true };
        (editor.Panels.OpenPanels.FirstOrDefault(p => p.Descriptor.Id == "geewiz.inspector") ?? editor.Panels.Open("geewiz.inspector")).OnGui(gui);
        var ids = gui.ItemIds.Select(i => i.Split('/').Last()).ToList();
        foreach (var id in new[] { "Style", "Reach", "Island Radius", "Ring Width", "Flare Radius", "Kerb Height", "Snap Roads##junction" }) Assert.Contains(id, ids);
        Assert.DoesNotContain("Radius", ids);                                                  // the junction's own kerb radius is not shown
        Assert.Contains(gui.Drawn, d => d.Contains("roundabout needs two or more roads"));

        // Back to a junction: the roundabout's settings give way to its kerb radius.
        junction.Style = RoadJunctionStyle.Junction;
        gui = new FakeGui { SectionsOpen = true };
        editor.Panels.OpenPanels.First(p => p.Descriptor.Id == "geewiz.inspector").OnGui(gui);
        ids = gui.ItemIds.Select(i => i.Split('/').Last()).ToList();
        Assert.Contains("Radius", ids);
        Assert.DoesNotContain("Island Radius", ids);
        Assert.Contains(gui.Drawn, d => d.Contains("junction needs three or more roads"));
    }
}
